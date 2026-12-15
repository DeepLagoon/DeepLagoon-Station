using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Worldgen.Components;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server.Worldgen.Systems;

/// <summary>
///     Periodically saves world entities (maps/grids) marked with <see cref="WorldAutosaveComponent"/>.
///     Save capture is done on the main thread; file write is offloaded.
/// </summary>
public sealed class WorldAutosaveSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IResourceManager _resMan = default!;
    [Dependency] private MapLoaderSystem _loader = default!;

    private ISawmill _sawmill = default!;
    private bool _enabled;
    private float _intervalMinutes = 10f;
    private int _backups = 5;
    private Task<SaveResult>? _pending;
    private EntityUid _saving;
    private ResPath _savingPath;

    private readonly record struct SaveResult(ResPath Path, long Bytes, TimeSpan Duration);

    public override void Initialize()
    {
        base.Initialize();
        _sawmill = Logger.GetSawmill("world.autosave");
        Subs.CVar(_cfg, CCVars.WorldAutosaveEnabled, v => _enabled = v, true);
        Subs.CVar(_cfg, CCVars.WorldAutosaveIntervalMinutes, v => _intervalMinutes = MathF.Max(0.5f, v), true);
        Subs.CVar(_cfg, CCVars.WorldAutosaveBackups, v => _backups = Math.Max(1, v), true);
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

        if (!_enabled)
            return;

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<WorldAutosaveComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var save, out _))
        {
            if (!save.Enabled || LifeStage(uid) >= EntityLifeStage.Terminating)
                continue;
            if (save.NextSave == TimeSpan.Zero)
            {
                save.NextSave = now + Interval();
                continue;
            }
            if (save.NextSave > now)
                continue;

            save.NextSave = now + Interval();
            TryStartSave(uid, save);
            return;
        }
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
                _sawmill.Error($"World autosave shutdown flush failed: {e}");
            }
        }

        if (!_enabled)
            return;

        // Best-effort final pass.
        var query = EntityQueryEnumerator<WorldAutosaveComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var save, out _))
        {
            if (!save.Enabled || LifeStage(uid) >= EntityLifeStage.Terminating)
                continue;
            TrySaveNow(uid, save);
        }
    }

    private TimeSpan Interval() => TimeSpan.FromMinutes(_intervalMinutes);

    private void TryStartSave(EntityUid uid, WorldAutosaveComponent comp)
    {
        if (_pending != null)
            return;

        try
        {
            var path = ResolvePath(uid, comp);
            var (data, category) = _loader.SerializeEntitiesRecursive([uid]);
            if (category is not (FileCategory.Map or FileCategory.Grid))
            {
                _sawmill.Warning($"Skipping world autosave for {ToPrettyString(uid)}: unsupported category {category}.");
                return;
            }

            var start = _timing.RealTime;
            var storage = _resMan.UserData;
            if (storage is VirtualWritableDirProvider)
            {
                Report(Write(storage, path, data, start));
                return;
            }

            _saving = uid;
            _savingPath = path;
            _pending = Task.Run(() => Write(storage, path, data, start));
        }
        catch (Exception e)
        {
            _sawmill.Error($"World autosave failed for {ToPrettyString(uid)}: {e}");
        }
    }

    private void TrySaveNow(EntityUid uid, WorldAutosaveComponent comp)
    {
        try
        {
            var path = ResolvePath(uid, comp);
            var (data, category) = _loader.SerializeEntitiesRecursive([uid]);
            if (category is not (FileCategory.Map or FileCategory.Grid))
                return;
            Report(Write(_resMan.UserData, path, data, _timing.RealTime));
        }
        catch (Exception e)
        {
            _sawmill.Error($"Final world autosave failed for {ToPrettyString(uid)}: {e}");
        }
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
            _sawmill.Error($"World autosave failed for {ToPrettyString(_saving)} to {_savingPath}: {e}");
        }
    }

    private void Report(SaveResult result)
    {
        _sawmill.Info($"World autosave wrote {result.Path} ({result.Bytes} bytes) in {result.Duration.TotalMilliseconds:N0} ms.");
        PruneBackups(result.Path.Directory);
    }

    private ResPath ResolvePath(EntityUid uid, WorldAutosaveComponent comp)
    {
        if (!string.IsNullOrWhiteSpace(comp.Path))
            return new ResPath(comp.Path).ToRootedPath();

        var name = MetaData(uid).EntityName;
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        if (string.IsNullOrWhiteSpace(name))
            name = uid.ToString();
        return new ResPath($"/WorldSaves/{name}/latest.yml").ToRootedPath();
    }

    private SaveResult Write(IWritableDirProvider storage, ResPath path, MappingDataNode node, TimeSpan started)
    {
        using var yaml = new MemoryStream();
        using (var writer = new StreamWriter(yaml, leaveOpen: true))
            node.Write(writer);

        var dir = path.Directory;
        storage.CreateDir(dir);
        var tmp = dir / $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = storage.Open(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                yaml.WriteTo(file);
            // keep timestamped backup before replacing latest
            if (storage.Exists(path))
            {
                var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss");
                storage.Rename(path, dir / $"{stamp}.yml");
            }
            storage.Rename(tmp, path);
        }
        catch
        {
            storage.Delete(tmp);
            throw;
        }

        return new SaveResult(path, yaml.Length, _timing.RealTime - started);
    }

    private void PruneBackups(ResPath dir)
    {
        try
        {
            var storage = _resMan.UserData;
            if (!storage.Exists(dir))
                return;
            var files = storage.Find($"{dir.ToRelativePath()}/").files
                .Where(p => p.Filename.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) && p.Filename != "latest.yml")
                .OrderByDescending(p => p.Filename)
                .ToList();
            for (var i = _backups; i < files.Count; i++)
                storage.Delete(files[i]);
        }
        catch (Exception e)
        {
            _sawmill.Warning($"Failed to prune world autosave backups in {dir}: {e}");
        }
    }
}
