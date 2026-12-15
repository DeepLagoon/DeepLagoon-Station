using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.GameTicking;
using Content.Server.Mind;
using Content.Server.Worldgen.Components;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server.Worldgen.Systems;

/// <summary>
/// Saves a full round snapshot (all maps) periodically and restores it after an unclean shutdown.
/// </summary>
public sealed class RoundSaveSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IResourceManager _resMan = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private MindSystem _mind = default!;

    private ISawmill _sawmill = default!;
    private bool _enabled;
    private bool _restoreOnCrash;
    private float _intervalMinutes = 2f;
    private int _backups = 5;
    private TimeSpan _nextSave;
    private Task<SaveResult>? _pending;
    private bool _dirtyRound;
    public bool RestoredSnapshotLoaded { get; private set; }

    private static readonly ResPath Root = new("/RoundSaves");
    private static readonly ResPath LatestDir = new("/RoundSaves/latest");
    private static readonly ResPath DirtyMarker = new("/RoundSaves/dirty.marker");
    private static readonly ResPath ManifestName = new("manifest.yml");

    private readonly record struct SaveResult(string Directory, int Maps, long Bytes, TimeSpan Duration);

    public override void Initialize()
    {
        base.Initialize();
        _sawmill = Logger.GetSawmill("roundsave");
        Subs.CVar(_cfg, CCVars.RoundSaveEnabled, v => _enabled = v, true);
        Subs.CVar(_cfg, CCVars.RoundSaveRestoreOnCrash, v => _restoreOnCrash = v, true);
        Subs.CVar(_cfg, CCVars.RoundSaveIntervalMinutes, v => _intervalMinutes = MathF.Max(0.25f, v), true);
        Subs.CVar(_cfg, CCVars.RoundSaveBackups, v => _backups = Math.Max(1, v), true);

        SubscribeLocalEvent<RoundStartedEvent>(OnRoundStarted);
        SubscribeLocalEvent<RoundEndMessageEvent>(OnRoundEnded);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
    }

    private void OnRoundStarted(RoundStartedEvent ev)
    {
        _dirtyRound = true;
        _nextSave = _timing.RealTime + Interval();
        MarkDirty(true);
    }

    private void OnRoundEnded(RoundEndMessageEvent ev)
    {
        // Handled from GameTicker.EndRound to ensure save happens before post-round cleanup.
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        MarkClean();
        _dirtyRound = false;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_pending != null)
        {
            if (!_pending.IsCompleted)
                return;
            CompletePending();
        }

        if (!_enabled || !_dirtyRound)
            return;

        if (_ticker.RunLevel != GameRunLevel.InRound)
            return;

        if (_timing.RealTime < _nextSave)
            return;

        _nextSave = _timing.RealTime + Interval();
        TryStartSave("autosave");
    }

    public override void Shutdown()
    {
        base.Shutdown();

        if (_pending is { IsCompleted: false })
        {
            try
            {
                _pending.Wait();
                CompletePending();
            }
            catch (Exception e)
            {
                _sawmill.Error($"Round save shutdown flush failed: {e}");
            }
        }

        if (_enabled && _dirtyRound && _ticker.RunLevel == GameRunLevel.InRound)
        {
            TrySaveNow("shutdown");
            MarkDirty(true);
        }
    }

    private TimeSpan Interval() => TimeSpan.FromMinutes(_intervalMinutes);

    public bool TryReattachRestoredPlayer(ICommonSession session, EntityUid? mindId, MindComponent? mind)
    {
        if (!_enabled || !RestoredSnapshotLoaded)
            return false;
        if (_ticker.RunLevel != GameRunLevel.InRound)
            return false;
        if (session.AttachedEntity is { Valid: true } attached && !Deleted(attached) && !Terminating(attached))
            return false;
        if (mind?.CurrentEntity is { Valid: true } current && !Deleted(current) && !Terminating(current))
            return false;

        EntityUid? restoredBody = null;
        var query = EntityQueryEnumerator<RoundSavePlayerBodyComponent, MindContainerComponent, TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var marker, out var container, out _, out var meta))
        {
            if (marker.UserId != session.UserId)
                continue;
            if (meta.EntityLifeStage >= EntityLifeStage.Terminating)
                continue;
            if (Deleted(uid) || Terminating(uid))
                continue;
            if (container.Mind is { } existingMind && existingMind != mindId &&
                TryComp(existingMind, out MindComponent? existingMindComp) &&
                existingMindComp.UserId is { } otherUser &&
                otherUser != session.UserId &&
                _players.TryGetSessionById(otherUser, out var otherSession) &&
                otherSession.AttachedEntity == uid)
            {
                continue;
            }

            restoredBody = uid;
            break;
        }

        if (restoredBody == null)
            return false;

        var targetMind = mindId;
        var targetMindComp = mind;
        if (targetMind == null || targetMindComp == null)
        {
            var created = _mind.GetOrCreateMind(session.UserId);
            targetMind = created.Owner;
            targetMindComp = created.Comp;
        }

        _mind.TransferTo(targetMind.Value, restoredBody.Value, ghostCheckOverride: true, mind: targetMindComp);
        if (!_players.SetAttachedEntity(session, restoredBody.Value))
        {
            _sawmill.Error($"Failed to attach restored player {session.Name} to {ToPrettyString(restoredBody.Value)}.");
            return false;
        }

        _ticker.PlayerJoinGame(session);
        _sawmill.Info($"Reattached restored player {session.Name} to {ToPrettyString(restoredBody.Value)} after round snapshot restore.");
        return true;
    }

    public bool TryRestoreLatestIfNeeded()
    {
        if (!_enabled || !_restoreOnCrash)
            return false;

        var storage = _resMan.UserData;
        if (!storage.Exists(DirtyMarker))
            return false;
        if (!storage.Exists(LatestDir / ManifestName))
        {
            _sawmill.Warning("Dirty round marker found but no round snapshot manifest exists; starting fresh.");
            MarkClean();
            return false;
        }

        try
        {
            _sawmill.Info("Unclean shutdown detected, attempting round snapshot restore...");
            var manifestText = storage.ReadAllText(LatestDir / ManifestName);
            var manifest = ParseManifest(manifestText);
            if (manifest.Maps.Count == 0)
            {
                _sawmill.Warning("Round snapshot manifest had no maps; starting fresh.");
                MarkClean();
                return false;
            }

            MapId? defaultMap = manifest.DefaultMap is { } def ? new MapId(def) : null;
            var loadedAny = false;
            foreach (var entry in manifest.Maps.OrderBy(m => m.MapId))
            {
                var path = LatestDir / entry.File;
                if (!storage.Exists(path))
                {
                    _sawmill.Warning($"Round snapshot missing map file {path}, skipping.");
                    continue;
                }

                var opts = DeserializationOptions.Default with { InitializeMaps = false };
                bool ok;
                if (entry.IsGrid)
                {
                    var targetMap = defaultMap ?? new MapId(entry.MapId);
                    ok = _loader.TryLoadGrid(targetMap, path, out _, opts);
                }
                else
                {
                    ok = _loader.TryLoadMapWithId(new MapId(entry.MapId), path, out _, out _, opts);
                }

                if (!ok)
                {
                    _sawmill.Error($"Failed to load round snapshot map file {path}.");
                    continue;
                }

                loadedAny = true;
                defaultMap ??= new MapId(entry.MapId);
            }

            if (!loadedAny)
            {
                _sawmill.Error("Round snapshot restore failed (no maps loaded); falling back to clean start.");
                MarkClean();
                return false;
            }

            if (defaultMap != null)
                _ticker.SetRestoredDefaultMap(defaultMap.Value);

            _ticker.RoundRestoredFromSnapshot = true;
            RestoredSnapshotLoaded = true;
            _sawmill.Info($"Round snapshot restored from {LatestDir} ({manifest.Maps.Count} entries).");
            _dirtyRound = true;
            _nextSave = _timing.RealTime + Interval();
            return true;
        }
        catch (Exception e)
        {
            _sawmill.Error($"Round snapshot restore failed, falling back to clean start: {e}");
            MarkClean();
            return false;
        }
    }

    private void TryStartSave(string reason)
    {
        if (_pending != null)
            return;

        try
        {
            var maps = CollectMaps();
            if (maps.Count == 0)
                return;

            var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss");
            var targetDir = Root / stamp;
            var storage = _resMan.UserData;
            storage.CreateDir(targetDir);

            var manifest = new MappingDataNode();
            manifest["version"] = new ValueDataNode("1");
            manifest["reason"] = new ValueDataNode(reason);
            manifest["savedAtUtc"] = new ValueDataNode(DateTime.UtcNow.ToString("O"));
            manifest["defaultMap"] = new ValueDataNode((GetDefaultMapId() ?? 0).ToString());
            var mapsNode = new SequenceDataNode();
            long bytes = 0;

            foreach (var (uid, mapId, name, isGrid) in maps)
            {
                var file = new ResPath(Sanitize(name) + $"_{mapId}.yml");
                var (node, category) = _loader.SerializeEntitiesRecursive([uid]);
                if (category is not (FileCategory.Map or FileCategory.Grid))
                {
                    _sawmill.Warning($"Skipping round snapshot for {ToPrettyString(uid)}: unsupported category {category}.");
                    continue;
                }

                bytes += WriteNode(storage, targetDir / file, node);

                var entry = new MappingDataNode
                {
                    ["mapId"] = new ValueDataNode(mapId.ToString()),
                    ["name"] = new ValueDataNode(name),
                    ["file"] = new ValueDataNode(file.ToString()),
                    ["isGrid"] = new ValueDataNode(isGrid ? "true" : "false"),
                };
                mapsNode.Add(entry);
            }

            manifest["maps"] = mapsNode;
            bytes += WriteNode(storage, targetDir / ManifestName, manifest);

            _pending = Task.Run(() => FinalizeSave(storage, targetDir.ToString(), mapsNode.Count, bytes, _timing.RealTime));
        }
        catch (Exception e)
        {
            _sawmill.Error($"Round snapshot save failed: {e}");
        }
    }

    private void TrySaveNow(string reason)
    {
        if (_pending is { IsCompleted: false })
        {
            try
            {
                _pending.Wait();
                CompletePending();
            }
            catch (Exception e)
            {
                _sawmill.Error($"Round save pending flush failed: {e}");
            }
        }
        else if (_pending != null)
        {
            CompletePending();
        }

        try
        {
            var maps = CollectMaps();
            if (maps.Count == 0)
                return;
            var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss") + "-" + reason;
            var targetDir = Root / stamp;
            var storage = _resMan.UserData;
            storage.CreateDir(targetDir);

            var manifest = new MappingDataNode();
            manifest["version"] = new ValueDataNode("1");
            manifest["reason"] = new ValueDataNode(reason);
            manifest["savedAtUtc"] = new ValueDataNode(DateTime.UtcNow.ToString("O"));
            manifest["defaultMap"] = new ValueDataNode((GetDefaultMapId() ?? 0).ToString());
            var mapsNode = new SequenceDataNode();
            long bytes = 0;
            foreach (var (uid, mapId, name, isGrid) in maps)
            {
                var file = new ResPath(Sanitize(name) + $"_{mapId}.yml");
                var (node, category) = _loader.SerializeEntitiesRecursive([uid]);
                if (category is not (FileCategory.Map or FileCategory.Grid))
                    continue;
                bytes += WriteNode(storage, targetDir / file, node);
                var entry = new MappingDataNode
                {
                    ["mapId"] = new ValueDataNode(mapId.ToString()),
                    ["name"] = new ValueDataNode(name),
                    ["file"] = new ValueDataNode(file.ToString()),
                    ["isGrid"] = new ValueDataNode(isGrid ? "true" : "false"),
                };
                mapsNode.Add(entry);
            }

            manifest["maps"] = mapsNode;
            bytes += WriteNode(storage, targetDir / ManifestName, manifest);
            Report(FinalizeSave(storage, targetDir.ToString(), mapsNode.Count, bytes, _timing.RealTime));
        }
        catch (Exception e)
        {
            _sawmill.Error($"Immediate round snapshot failed: {e}");
        }
    }

    private SaveResult FinalizeSave(IWritableDirProvider storage, string dir, int maps, long bytes, TimeSpan started)
    {
        var target = new ResPath(dir);
        var backup = Root / $"backup-{DateTime.UtcNow:yyyy-MM-dd_HH-mm-ss}";
        if (storage.Exists(LatestDir))
        {
            try
            {
                storage.Rename(LatestDir, backup);
            }
            catch
            {
                backup = default;
            }
        }

        storage.CreateDir(LatestDir);
        foreach (var file in storage.Find($"{target.ToRelativePath()}/").files)
        {
            var name = file.Filename;
            using var src = storage.OpenRead(file);
            using var dst = storage.Open(LatestDir / name, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
        }

        try
        {
            foreach (var file in storage.Find($"{target.ToRelativePath()}/").files)
                storage.Delete(file);
            storage.Delete(target);
        }
        catch
        {
            // ignore cleanup failure
        }

        PruneBackups();
        MarkDirty(true);
        return new SaveResult(LatestDir.ToString(), maps, bytes, _timing.RealTime - started);
    }

    private void CompletePending()
    {
        var task = _pending;
        _pending = null;
        if (task == null)
            return;
        try
        {
            Report(task.GetAwaiter().GetResult());
        }
        catch (Exception e)
        {
            _sawmill.Error($"Round snapshot save failed: {e}");
        }
    }

    private void Report(SaveResult result)
    {
        _sawmill.Info($"Round snapshot wrote {result.Directory} ({result.Maps} maps, {result.Bytes} bytes) in {result.Duration.TotalMilliseconds:N0} ms.");
    }

    private List<(EntityUid Uid, int MapId, string Name, bool IsGrid)> CollectMaps()
    {
        var list = new List<(EntityUid, int, string, bool)>();
        var query = EntityQueryEnumerator<MapComponent, MetaDataComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var map, out var meta, out _))
        {
            if (meta.EntityLifeStage >= EntityLifeStage.Terminating)
                continue;
            if (map.MapId == MapId.Nullspace)
                continue;
            list.Add((uid, (int) map.MapId, meta.EntityName ?? $"map-{map.MapId}", false));
        }
        return list;
    }

    private int? GetDefaultMapId()
    {
        if (_ticker is GameTicker ticker)
            return (int) ticker.DefaultMap;
        return null;
    }

    private static long WriteNode(IWritableDirProvider storage, ResPath path, MappingDataNode node)
    {
        using var ms = new MemoryStream();
        using (var writer = new StreamWriter(ms, leaveOpen: true))
            node.Write(writer);
        ms.Position = 0;
        using (var file = storage.Open(path, FileMode.Create, FileAccess.Write, FileShare.None))
            ms.CopyTo(file);
        return ms.Length;
    }

    private void PruneBackups()
    {
        try
        {
            var storage = _resMan.UserData;
            if (!storage.Exists(Root))
                return;
            var dirs = storage.Find($"{Root.ToRelativePath()}/").directories
                .Where(p => p.Filename.StartsWith("backup-", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Filename)
                .ToList();
            for (var i = _backups; i < dirs.Count; i++)
            {
                DeleteDirRecursive(storage, dirs[i]);
            }
        }
        catch (Exception e)
        {
            _sawmill.Warning($"Failed to prune round save backups: {e}");
        }
    }

    private static void DeleteDirRecursive(IWritableDirProvider storage, ResPath dir)
    {
        if (!storage.Exists(dir))
            return;
        foreach (var file in storage.Find($"{dir.ToRelativePath()}/").files)
            storage.Delete(file);
        foreach (var child in storage.Find($"{dir.ToRelativePath()}/").directories)
            DeleteDirRecursive(storage, child);
        storage.Delete(dir);
    }

    private void MarkDirty(bool dirty)
    {
        try
        {
            var storage = _resMan.UserData;
            storage.CreateDir(Root);
            if (dirty)
            {
                using var f = storage.Open(DirtyMarker, FileMode.Create, FileAccess.Write, FileShare.None);
                using var w = new StreamWriter(f);
                w.Write(DateTime.UtcNow.ToString("O"));
            }
            else
            {
                if (storage.Exists(DirtyMarker))
                    storage.Delete(DirtyMarker);
            }
        }
        catch (Exception e)
        {
            _sawmill.Warning($"Failed to update round save marker: {e}");
        }
    }

    private void MarkClean() => MarkDirty(false);

    public void SaveAndMarkClean(string reason)
    {
        if (_enabled && _ticker.RunLevel == GameRunLevel.InRound)
            TrySaveNow(reason);
        MarkClean();
        _dirtyRound = false;
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = "map";
        if (name.Length > 40)
            name = name[..40];
        return name;
    }

    private sealed record ManifestEntry(int MapId, string File, string Name, bool IsGrid);
    private sealed record RoundManifest(int? DefaultMap, List<ManifestEntry> Maps);

    private static RoundManifest ParseManifest(string text)
    {
        using var reader = new StringReader(text);
        var docs = DataNodeParser.ParseYamlStream(reader);
        if (docs == null)
            return new RoundManifest(null, new List<ManifestEntry>());

        MappingDataNode? root = null;
        foreach (var doc in docs)
        {
            if (doc.Root is MappingDataNode m)
            {
                root = m;
                break;
            }
        }

        if (root == null)
            return new RoundManifest(null, new List<ManifestEntry>());

        int? def = null;
        if (root.TryGet("defaultMap", out var defNode) && defNode is ValueDataNode defValNode && int.TryParse(defValNode.Value, out var defVal))
            def = defVal;

        var maps = new List<ManifestEntry>();
        if (root.TryGet("maps", out var seqNode) && seqNode is SequenceDataNode seq)
        {
            foreach (var n in seq.Sequence)
            {
                if (n is not MappingDataNode m)
                    continue;
                var mapId = m.TryGet("mapId", out var idNode) && idNode is ValueDataNode idVal && int.TryParse(idVal.Value, out var id) ? id : 0;
                var file = m.TryGet("file", out var fNode) && fNode is ValueDataNode fVal ? fVal.Value : string.Empty;
                var name = m.TryGet("name", out var nNode) && nNode is ValueDataNode nVal ? nVal.Value : "map";
                var isGrid = m.TryGet("isGrid", out var gNode) && gNode is ValueDataNode gVal && bool.TryParse(gVal.Value, out var g) && g;
                if (!string.IsNullOrWhiteSpace(file))
                    maps.Add(new ManifestEntry(mapId, file, name, isGrid));
            }
        }
        return new RoundManifest(def, maps);
    }
}
