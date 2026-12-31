using Stopwatch = System.Diagnostics.Stopwatch;
using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server.Administration.Logs;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Events;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Database;
using Content.Shared.Damage;
using Content.Shared.Mobs.Systems;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Content.Shared.GameTicking;
using Content.Shared.Ghost;
using Content.Shared.Item;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Content.Shared.Tag;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Enumerators;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Reconstruction;

[CVarDefs]
public sealed class TraceCVars
{
    // Empty disables collection. Never fall back to the game volume when the archive mount is absent.
    public static readonly CVarDef<string> Directory = CVarDef.Create("reconstruction.directory", "", CVar.SERVERONLY);
    // Optional separate working volume. Directory then holds only completed archives.
    public static readonly CVarDef<string> ActiveDirectory = CVarDef.Create("reconstruction.active_directory", "", CVar.SERVERONLY);
    public static readonly CVarDef<int> ArchiveGB = CVarDef.Create("reconstruction.archive_gb", 100, CVar.SERVERONLY);
    public static readonly CVarDef<string> Evidence = CVarDef.Create("reconstruction.evidence", "", CVar.SERVERONLY);
}

public sealed partial class ReconstructionSystem : SharedReconstructionSystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private ItemHistorySystem _items = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IAdminLogManager _logs = default!;

    [Dependency] private MobThresholdSystem _thresholds = default!;
    private readonly Dictionary<EntityUid, TraceVitals> _lastVitals = new();
    private EntityQuery<ProjectileComponent> _projectiles;
    private EntityQuery<ActorComponent> _actors;
    private EntityQuery<DoorComponent> _doors;
    private EntityQuery<MapGridComponent> _grids;
    private EntityQuery<ItemComponent> _itemQuery;
    private EntityQuery<MobStateComponent> _mobs;
    private EntityQuery<UserInterfaceComponent> _interfaces;
    private EntityQuery<PhysicsComponent> _bodies;
    private TraceArchive? _archive;
    private readonly TraceShapes _known = new();
    private readonly Dictionary<EntityUid, Pose> _poses = new();
    private readonly Queue<EntityUid> _paths = new();
    private readonly HashSet<EntityUid> _sampling = new();
    private readonly Queue<EntityUid> _pendingGrids = new();
    private GridTileEnumerator _tiles;
    private EntityUid _scanning;
    private int _round, _highest, _scan, _ceiling, _sampleWork;
    private long _origin, _link;
    private TimeSpan _nextFlush, _nextRetry;
    private bool _initializing, _recovering;
    private TimeSpan _nextWarning;
    private readonly record struct Pose(int Map, int Grid, float X, float Y, float Angle);
    private long Now => _origin + (long)_clock.RealTime.TotalMilliseconds;
    public override bool Enabled => _round > 0 && _archive is { Paused: false };
    public override long NewLink() => ++_link;

    public override void Initialize()
    {
        base.Initialize();
        _projectiles = GetEntityQuery<ProjectileComponent>();
        _actors = GetEntityQuery<ActorComponent>();
        _doors = GetEntityQuery<DoorComponent>();
        _grids = GetEntityQuery<MapGridComponent>();
        _itemQuery = GetEntityQuery<ItemComponent>();
        _mobs = GetEntityQuery<MobStateComponent>();
        _interfaces = GetEntityQuery<UserInterfaceComponent>();
        _bodies = GetEntityQuery<PhysicsComponent>();
        SetupReview();
        RegisterCapture();
        var directory = _config.GetCVar(TraceCVars.Directory);
        if (string.IsNullOrWhiteSpace(directory)) return;
        var active = _config.GetCVar(TraceCVars.ActiveDirectory);
        var separate = !string.IsNullOrWhiteSpace(active);
        var limit = _config.GetCVar(TraceCVars.ArchiveGB);
        if (!Path.IsPathFullyQualified(directory) || (separate && (!Path.IsPathFullyQualified(active) || limit <= 0 ||
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(active)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))))
        {
            Log.Error("Проверьте абсолютные пути и лимит архива реконструкции. Каталоги должны различаться.");
            return;
        }
        StartRecording(separate ? active : directory, 0, archiveDirectory: separate ? directory : null,
            archiveLimit: limit * 1_000_000_000L);
    }

    public void StartRecording(string directory, int round, Func<bool>? reserveCheck = null,
        string? archiveDirectory = null, long archiveLimit = 100_000_000_000L)
    {
        if (_archive != null) throw new InvalidOperationException("Recording already configured.");
        _archive = new TraceArchive(directory, reserveCheck: reserveCheck,
            archiveDirectory: archiveDirectory, archiveLimit: archiveLimit);
        _origin = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (long)_clock.RealTime.TotalMilliseconds;
        if (round > 0) Begin(round);
    }
    public void StopRecording()
    {
        Finish();
        DrainRecording();
        _archive = null;
    }
    public TraceArchive? Journal => _archive;

    private void RegisterCapture()
    {
        EntityManager.EntityInitialized += OnInitialized;
        EntityManager.EntityDeleted += OnDeleted;
        if (_logs is AdminLogManager manager) manager.Recorded += OnAdmin;
        SubscribeLocalEvent<RoundStartingEvent>(ev => Begin(ev.Id));
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Finish(closed: true));
        SubscribeLocalEvent<PlayerAttachedEvent>(ev => Attach(ev.Entity, ev.Player));
        SubscribeLocalEvent<PlayerDetachedEvent>(ev =>
        {
            if (!Enabled) return;
            Record(TraceKind.Detach, subject: ev.Entity, user: ev.Player.UserId.UserId);
            if (_known.GetValueOrDefault(ev.Entity) == TraceShape.Person) Identify(ev.Entity, TraceShape.Body);
        });
        SubscribeLocalEvent<DoorComponent, DoorStateChangedEvent>((uid, _, ev) =>
        {
            if (Enabled) { Observe(uid); Record(TraceKind.Door, subject: uid, count: (int)ev.State); }
        });
        // Raised after threshold evaluation for damage, healing and threshold changes.
        SubscribeLocalEvent<MobThresholdChecked>((ref MobThresholdChecked ev) =>
        {
            if (Enabled && _lastVitals.ContainsKey(ev.Target)) CaptureVitals(ev.Target);
        });
        SubscribeLocalEvent<MobStateChangedEvent>(ev =>
        {
            var uid = ev.Target;
            if (!Enabled || !_known.TryGetValue(uid, out var shape)) return;
            if (shape == TraceShape.Person && ev.NewMobState == MobState.Dead) Identify(uid, TraceShape.Body);
            if (shape == TraceShape.Body && ev.NewMobState != MobState.Dead && HasComp<ActorComponent>(uid))
                Identify(uid, TraceShape.Person);
            if (_lastVitals.ContainsKey(uid)) CaptureVitals(uid);
        });
        SubscribeLocalEvent<TileChangedEvent>(OnTiles);
        SubscribeLocalEvent<EntParentChangedMessage>(OnParent);
        SubscribeLocalEvent<PhysicsWakeEvent>(OnWake);
        SubscribeLocalEvent<PhysicsSleepEvent>(OnSleep);
    }
    public override void Shutdown()
    {
        EntityManager.EntityInitialized -= OnInitialized;
        EntityManager.EntityDeleted -= OnDeleted;
        if (_logs is AdminLogManager manager) manager.Recorded -= OnAdmin;
        StopReview();
        Finish();
        DrainRecording();
        base.Shutdown();
    }

    private void DrainRecording()
    {
        if (_archive is not { } journal) return;
        if (!journal.Drain(TimeSpan.FromSeconds(30)))
            Log.Error($"Реконструкция не завершена. Неподтверждённых событий {journal.Unconfirmed}. {journal.Fault} {Metrics(journal)}");
        else if (journal.Deferred > 0)
            Log.Warning($"Реконструкция завершена. Отдельно сохранено событий за сеанс {journal.Deferred}. Проверьте очередь восстановления.");
    }

    private void Begin(int round)
    {
        Finish(closed: _round > 0 && round > _round);
        if (_archive == null) return;
        _round = round;
        _archive.BeginRound(Now);
        StartScan();
    }
    private void StartScan()
    {
        _lastVitals.Clear();
        _known.Clear(); _poses.Clear(); _paths.Clear(); _sampling.Clear(); _pendingGrids.Clear();
        _scanning = default;
        _scan = 1; _ceiling = _highest;
        _initializing = true;
    }
    private void Finish(bool closed = false)
    {
        if (_round > 0) _archive?.FinishRound(_round, Now, closed);
        else _archive?.Flush();
        _round = 0;
        _recovering = _initializing = false;
        _wasPaused = false;
        _nextPauseChat = _nextResumeChat = _nextWarning = _nextRetry = TimeSpan.Zero;
        _lastVitals.Clear();
        _known.Clear(); _poses.Clear(); _sampling.Clear(); _paths.Clear(); _pendingGrids.Clear();
    }

    private void Emit(in TraceFact fact) => _archive?.TryWrite(_round, fact);
    private void OnAdmin(int round, int id, LogType type, System.Text.Json.JsonDocument json)
    {
        if (Enabled && round == _round && type is LogType.Pickup or LogType.Drop or LogType.BulletHit or LogType.Storage
            or LogType.HitScanHit or LogType.Throw or LogType.ThrowHit or LogType.ShipgunFired or LogType.ExplosionHit
            or LogType.Construction or LogType.ShuttleImpact or LogType.Teleport or LogType.ATMUsage or LogType.ShipYardUsage)
        {
            // Link the structured actor / target fields. Never parse formatted messages or copy arbitrary payloads.
            var actor = 0; var subject = 0; var target = 0;
            foreach (var field in json.RootElement.EnumerateObject())
            {
                if (field.Value.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !field.Value.TryGetProperty("id", out var token) || token.ValueKind != System.Text.Json.JsonValueKind.Number ||
                    !token.TryGetInt32(out var entity) || entity <= 0) continue;
                if (field.NameEquals("actor") || field.NameEquals("user") || field.NameEquals("player")) actor = entity;
                else if (subject == 0) subject = entity;
                else if (target == 0) target = entity;
            }
            Emit(new(Now, _clock.CurTick.Value, TraceKind.Log, actor, subject, target, Count: id, Value: (int)type));
        }
    }
    public override void Record(TraceKind kind, EntityUid? actor = null, EntityUid? subject = null, EntityUid? target = null,
        EntityUid? source = null, string? detail = null, int count = 0, float value = 0, long link = 0,
        MapCoordinates? from = null, MapCoordinates? to = null, long related = 0, Guid? user = null)
    {
        if (!Enabled) return;
        var origin = subject ?? actor ?? target;
        TransformComponent? place = null;
        if (origin is { } uid) TryComp(uid, out place);
        if (kind != TraceKind.Store && place != null &&
            (_items.IsStaging(place) || from == null && place.MapID == MapId.Nullspace)) return;
        if (actor is { } a) ObserveParticipant(a);
        if (subject is { } s && kind is not (TraceKind.Store or TraceKind.End))
            ObserveParticipant(s);
        if (target is { } t && kind != TraceKind.Alias) ObserveParticipant(t);
        if (source is { } weapon) ObserveParticipant(weapon);
        var at = from;
        if (at == null && place != null)
            at = _transform.GetMapCoordinates(place);
        if (at == null && actor is { } fallback && TryComp(fallback, out TransformComponent? other))
            at = _transform.GetMapCoordinates(fallback, other);
        var p = at.GetValueOrDefault();
        var end = to ?? p;
        Emit(new(Now, _clock.CurTick.Value, kind, (int)actor.GetValueOrDefault(), (int)subject.GetValueOrDefault(),
            (int)target.GetValueOrDefault(), (int)source.GetValueOrDefault(), (int)p.MapId, p.X, p.Y, end.X, end.Y,
            count, value, link, related, detail is { Length: > 65536 } ? detail[..65536] : detail, user.GetValueOrDefault()));
    }

    private void ObserveParticipant(EntityUid uid)
    {
        if (uid.Valid && !_known.ContainsKey(uid) && Enabled) ObserveNew(uid, true);
    }
    private void OnInitialized(Entity<MetaDataComponent> ent)
    {
        _highest = Math.Max(_highest, (int)ent.Owner);
        if (Enabled) Observe(ent.Owner);
    }
    private void OnDeleted(Entity<MetaDataComponent> ent)
    {
        if (_round == 0 || !_known.Remove(ent.Owner)) return;
        _lastVitals.Remove(ent.Owner);
        _poses.Remove(ent.Owner); _sampling.Remove(ent.Owner);
        if (Enabled) Emit(new(Now, _clock.CurTick.Value, TraceKind.End, Subject: (int)ent.Owner));
    }
    private void Attach(EntityUid uid, ICommonSession player)
    {
        if (!Enabled || _items.IsStaging(uid)) return;
        Identify(uid, HasComp<GhostComponent>(uid) ? TraceShape.Ghost : TraceShape.Person);
        Record(TraceKind.Attach, subject: uid, detail: player.Name, user: player.UserId.UserId);
    }
    public override void Observe(EntityUid uid)
    {
        if (Enabled && !_known.ContainsKey(uid)) ObserveNew(uid, false);
    }

    private void ObserveNew(EntityUid uid, bool participant)
    {
        if (!TryComp(uid, out TransformComponent? x) ||
            x.MapID == MapId.Nullspace || !TryComp(uid, out MetaDataComponent? meta) ||
            TerminatingOrDeleted(uid, meta) || _projectiles.HasComp(uid)) return;

        TraceShape kind;
        _actors.TryComp(uid, out var actor);
        _doors.TryComp(uid, out var door);
        if (_grids.HasComp(uid)) kind = TraceShape.Grid;
        else if (actor != null) kind = HasComp<GhostComponent>(uid) ? TraceShape.Ghost : TraceShape.Person;
        else if (_itemQuery.HasComp(uid)) kind = TraceShape.Item;
        else if (door != null) kind = TraceShape.Door;
        else if (_mobs.HasComp(uid))
        {
            if (!participant || HasComp<MapComponent>(uid)) return;
            kind = TraceShape.Npc;
        }
        else if (_interfaces.HasComp(uid)) kind = TraceShape.Equipment;
        else if (_bodies.TryComp(uid, out var body) && body.CanCollide && !HasComp<MapComponent>(uid))
            kind = _tags.HasTag(uid, "Window") ? TraceShape.Window : _tags.HasTag(uid, "Wall") ? TraceShape.Wall : TraceShape.Obstacle;
        else if (participant && !HasComp<MapComponent>(uid)) kind = TraceShape.Equipment;
        else return;

        if (_items.IsStaging(x)) return;
        Identify(uid, kind, x, meta, door);
        if (actor != null)
            Record(TraceKind.Attach, subject: uid, detail: actor.PlayerSession.Name, user: actor.PlayerSession.UserId.UserId);
    }

    private void Identify(EntityUid uid, TraceShape kind)
    {
        if (!TryComp(uid, out TransformComponent? x) || !TryComp(uid, out MetaDataComponent? meta)) return;
        _doors.TryComp(uid, out var door);
        Identify(uid, kind, x, meta, door);
    }

    private void Identify(EntityUid uid, TraceShape kind, TransformComponent x, MetaDataComponent meta, DoorComponent? door)
    {
        if (kind == TraceShape.Person && _mobs.TryComp(uid, out var mob) && mob.CurrentState == MobState.Dead)
            kind = TraceShape.Body;
        var first = _known.Set(uid, kind);
        var pose = Position(uid, x);
        var name = meta.EntityName;
        if (name.Length > 128) name = name[..128];
        Emit(new(Now, _clock.CurTick.Value, kind == TraceShape.Grid ? TraceKind.Grid : TraceKind.Spawn,
            Subject: (int)uid, Target: pose.Grid, Source: door == null ? 0 : (int)door.State, Map: pose.Map, X: pose.X, Y: pose.Y, Count: (int)kind, Value: pose.Angle, Detail: name) { Prototype = meta.EntityPrototype?.ID });
        if (kind is TraceShape.Person or TraceShape.Body or TraceShape.Ghost or TraceShape.Grid or TraceShape.Npc)
        {
            if (_sampling.Add(uid)) _paths.Enqueue(uid);
            _poses[uid] = pose;
        }
        if (kind is TraceShape.Person or TraceShape.Body or TraceShape.Npc) CaptureVitals(uid);
        else _lastVitals.Remove(uid);
        if (!first) return;
        if (kind == TraceShape.Grid) _pendingGrids.Enqueue(uid);
        else if (kind is not (TraceShape.Wall or TraceShape.Window)) _items.CaptureState(uid, x, meta);
    }
    private void CaptureVitals(EntityUid uid)
    {
        var state = _mobs.TryComp(uid, out var mob) ? mob.CurrentState : MobState.Invalid;
        var sample = TryComp<DamageableComponent>(uid, out var damage) &&
            _thresholds.TryGetThresholdForState(uid, MobState.Critical, out var critical)
            ? new TraceVitals(damage.TotalDamage.Value, critical.Value.Value, state)
            : new TraceVitals(0, 0, state);
        if (_lastVitals.TryGetValue(uid, out var last) && sample == last) return;
        _lastVitals[uid] = sample;
        Emit(TraceFact.Health(Now, _clock.CurTick.Value, (int)uid, sample));
    }

    private Pose Position(EntityUid uid, TransformComponent x)
    {
        var grid = x.GridUid;
        if (grid != null && grid != uid && grid == x.ParentUid)
            return new((int)x.MapID, (int)grid.Value, x.LocalPosition.X, x.LocalPosition.Y, (float)x.LocalRotation.Theta);
        var (p, angle) = _transform.GetWorldPositionRotation(x);
        return new((int)x.MapID, 0, p.X, p.Y, (float)angle.Theta);
    }
    private void Moved(EntityUid uid, bool path)
    {
        if (!TryComp(uid, out TransformComponent? x) || x.MapID == MapId.Nullspace || _items.IsStaging(x)) return;
        Moved(uid, path, x);
    }
    private void Moved(EntityUid uid, bool path, TransformComponent x)
    {
        var pose = Position(uid, x);
        if (path && _poses.TryGetValue(uid, out var old) && old == pose) return;
        if (_sampling.Contains(uid)) _poses[uid] = pose;
        Emit(new(Now, _clock.CurTick.Value, path ? TraceKind.Move : TraceKind.Relocate,
            Subject: (int)uid, Target: pose.Grid, Map: pose.Map, X: pose.X, Y: pose.Y, Value: pose.Angle));
    }
    private void OnParent(ref EntParentChangedMessage ev)
    {
        if (!Enabled) return;
        if (!_known.ContainsKey(ev.Entity))
        {
            // Some factories initialize in nullspace and publish the item afterwards.
            // Avoid observing components before initialization or in a parking staging map.
            if (ev.OldMapId == null && ev.Transform.MapID != MapId.Nullspace &&
                TryComp(ev.Entity, out MetaDataComponent? meta) && meta.EntityLifeStage >= EntityLifeStage.Initialized)
                Observe(ev.Entity);
            return;
        }
        if (ev.Transform.MapID == MapId.Nullspace || _items.IsStaging(ev.Transform))
        {
            _poses.Remove(ev.Entity);
            Emit(new(Now, _clock.CurTick.Value, TraceKind.Relocate, Subject: (int)ev.Entity));
            return;
        }
        Moved(ev.Entity, false, ev.Transform);
    }
    private void OnWake(ref PhysicsWakeEvent ev) => MotionBoundary(ev.Entity);
    private void OnSleep(ref PhysicsSleepEvent ev) => MotionBoundary(ev.Entity);
    private void MotionBoundary(EntityUid uid)
    {
        if (Enabled && _known.TryGetValue(uid, out var kind) && kind is TraceShape.Item or TraceShape.Obstacle or TraceShape.Equipment)
            Moved(uid, false);
    }
    private void OnTiles(ref TileChangedEvent ev)
    {
        if (!Enabled || !_known.ContainsKey(ev.Entity.Owner)) return;
        foreach (var c in ev.Changes)
        {
            if (!c.EmptyChanged) continue;
            Emit(new(Now, _clock.CurTick.Value, TraceKind.Floor, Subject: (int)ev.Entity.Owner,
                X: c.GridIndices.X, Y: c.GridIndices.Y, Count: c.NewTile.IsEmpty ? 0 : 1));
        }
    }

    // Spend the remaining headroom on live events. The initial scan is optional work per tick.
    internal static int ScanBudget(int backlog, int capacity) =>
        backlog >= capacity / 2 ? 0 : backlog >= capacity / 4 ? 32 : backlog >= capacity / 8 ? 128 : 4096;

    private void Baseline()
    {
        var start = Stopwatch.GetTimestamp();
        var archive = _archive!;
        var budget = ScanBudget(archive.Backlog, archive.Capacity);
        for (var i = 0; i < budget && Enabled && archive.Backlog < archive.Capacity / 2; i++)
        {
            if ((i & 31) == 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= .08) return;
            if (!_scanning.Valid && _pendingGrids.TryDequeue(out var grid))
            {
                if (!TryComp<MapGridComponent>(grid, out var map)) continue;
                _tiles = _map.GetAllTiles(grid, map); _scanning = grid;
            }
            if (_scanning.Valid)
            {
                if (!_known.ContainsKey(_scanning)) { _scanning = default; continue; }
                try
                {
                    if (_tiles.MoveNext(out var tile))
                    {
                        var v = tile.Value.GridIndices;
                        Emit(new(Now, _clock.CurTick.Value, TraceKind.Floor, Subject: (int)_scanning, X: v.X, Y: v.Y, Count: 1));
                        continue;
                    }
                }
                catch (InvalidOperationException) { _pendingGrids.Enqueue(_scanning); }
                _scanning = default; continue;
            }
            if (_scan <= _ceiling) { Observe(new EntityUid(_scan++)); continue; }
            if (_initializing)
            {
                Emit(new(Now, _clock.CurTick.Value, TraceKind.Checkpoint, Detail: "Начальное состояние собрано"));
                if (!Enabled) return;
                _initializing = false;
                if (_recovering) archive.Flush();
            }
            break;
        }
    }
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        ReviewUpdate();
        if (_archive == null || _round <= 0) return;
        if (_archive.Paused)
        {
            if (_clock.RealTime < _nextRetry) return;
            _nextRetry = _clock.RealTime + TimeSpan.FromSeconds(3);
            if (_archive.Resume(_round, Now, _clock.CurTick.Value))
            {
                _recovering = true;
                StartScan();
                Log.Warning($"Запись возобновлена, сбор состояния. {Metrics(_archive)}");
            }
            else if (_clock.RealTime >= _nextWarning)
            {
                _nextWarning = _clock.RealTime + TimeSpan.FromSeconds(30);
                Log.Warning($"Запись приостановлена. {PauseCause(_archive)}. {Metrics(_archive)}");
            }
            return;
        }
        if (_recovering && !_initializing && _archive.CheckpointSaved)
        {
            _recovering = false;
            RecoveryReady();
        }
        var ticks = Math.Max(1, (int)_clock.TickRate);
        _sampleWork += _paths.Count;
        var quota = _sampleWork / ticks;
        _sampleWork %= ticks;
        for (var i = 0; i < quota && _paths.TryDequeue(out var id); i++)
        {
            if (!_sampling.Contains(id)) continue;
            Moved(id, true);
            // Also notice components added/removed without a damage event.
            if (_lastVitals.ContainsKey(id)) CaptureVitals(id);
            _paths.Enqueue(id);
        }
        if (_initializing || _scanning.Valid || _pendingGrids.Count > 0) Baseline();
        if (_clock.RealTime >= _nextFlush)
        {
            _archive.Flush();
            _nextFlush = _clock.RealTime + TimeSpan.FromSeconds(5);
        }
    }
}
