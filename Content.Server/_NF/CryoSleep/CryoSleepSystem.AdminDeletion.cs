using System.Linq;
using Content.Server.Administration.Managers;
using Content.Server._Corvax.Respawn;
using Content.Shared.Database;
using Robust.Server.Console;
using Robust.Shared.ViewVariables;

namespace Content.Server._NF.CryoSleep;

public sealed partial class CryoSleepSystem
{
    [Dependency] private IServerConsoleHost _adminConsole = default!;
    [Dependency] private IAdminManager _administrators = default!;
    [Dependency] private IViewVariablesManager _variables = default!;

    private readonly HashSet<EntityUid> _administrativeDeletions = new();
    private readonly HashSet<EntityUid> _administrativeDeletionRoots = new();
    private bool _resolvingOriginalDeletion;

    private void InitAdministrativeDeletion()
    {
        // Capture queued deletion while the administrative command is still executing.
        _entityManager.EntityQueueDeleted += OnAdministrativeQueueDeletion;
        _entityManager.EntityDeleted += OnAdministrativeBodyDeleted;
        SubscribeLocalEvent<EntityTerminatingEvent>(OnAdministrativeTermination,
            before: [typeof(Content.Server.Mind.MindSystem)]);
        _variables.GetTypeHandler<EntityUid>().AddHandler(HandleAdministrativeDeletionPath, ListAdministrativeDeletionPaths);
    }

    public override void Shutdown()
    {
        _entityManager.EntityQueueDeleted -= OnAdministrativeQueueDeletion;
        _entityManager.EntityDeleted -= OnAdministrativeBodyDeleted;
        _variables.GetTypeHandler<EntityUid>().RemoveHandler(HandleAdministrativeDeletionPath, ListAdministrativeDeletionPaths);
        base.Shutdown();
    }

    /// <summary>Used only by permission-checked administrative UI actions.</summary>
    public void DeleteAdministratively(EntityUid target)
    {
        var marked = MarkAdministrativeDeletion(target);
        try { Del(target); }
        catch
        {
            if (marked) _administrativeDeletionRoots.Remove(target);
            throw;
        }
    }

    private bool AdministrativeCommand => _adminConsole.IsExecutingCommand &&
        (_adminConsole.ExecutingSession is not { } player || _administrators.IsAdmin(player));

    private void OnAdministrativeQueueDeletion(EntityUid target)
    {
        if (AdministrativeCommand) MarkAdministrativeDeletion(target);
    }

    private void OnAdministrativeTermination(ref EntityTerminatingEvent args)
    {
        if (_bodyCharacters.ContainsKey(args.Entity) &&
            (AdministrativeCommand || HasAdministrativeDeletionRoot(args.Entity)))
            _administrativeDeletions.Add(args.Entity);
    }

    private bool MarkAdministrativeDeletion(EntityUid target)
        => Exists(target) && _administrativeDeletionRoots.Add(target);

    private bool HasAdministrativeDeletionRoot(EntityUid body)
    {
        // Follow the current hierarchy during actual deletion, not when it was queued.
        // A body rescued from a queued parent must never inherit a future administrative exemption.
        var current = body;
        while (TryComp<TransformComponent>(current, out var transform))
        {
            if (_administrativeDeletionRoots.Contains(current) && Terminating(current)) return true;
            current = transform.ParentUid;
        }
        return false;
    }

    private void OnAdministrativeBodyDeleted(Entity<MetaDataComponent> entity)
    {
        var body = entity.Owner;
        _administrativeDeletionRoots.Remove(body);
        if (!_administrativeDeletions.Remove(body) || !_bodyCharacters.Remove(body, out var character)) return;
        _bodyMinds.Remove(body);
        if (_storedBodies.TryGetValue(character.User, out var stored))
        {
            stored.RemoveAll(entry => entry.Body == body);
            if (stored.Count == 0) _storedBodies.Remove(character.User);
        }
        // An old copy must never release the lock belonging to a newer original body.
        if (!_registeredBodies.TryGetValue(character.User, out var registered) ||
            !registered.TryGetValue(character.Id, out var original) || original.Body != body) return;
        registered.Remove(character.Id);
        if (registered.Count == 0) _registeredBodies.Remove(character.User);
        _usedCharacters.Remove(character.Id);
        _deadCharacters.Remove(character.Id);
        EntityManager.System<RespawnSystem>().ClearAdministrativeDeletionCooldown(character.User);
        _adminLogger.Add(LogType.LateJoin, LogImpact.Medium,
            $"{character.User} may reuse character {character.Id} after administrative deletion of original body {body}");
    }

    // Keep the engine's Delete/QueueDelete implementation and VV permissions. Only decorate its invocation.
    private ViewVariablesPath? HandleAdministrativeDeletionPath(EntityUid uid, string relativePath)
    {
        if (_resolvingOriginalDeletion || relativePath is not ("Delete" or "QueueDelete")) return null;
        ViewVariablesPath? original;
        _resolvingOriginalDeletion = true;
        try { original = _variables.ResolvePath($"/entity/{uid}/{relativePath}"); }
        finally { _resolvingOriginalDeletion = false; }
        if (original == null) return null;
        return ViewVariablesPath.FromInvoker(args =>
        {
            var marked = MarkAdministrativeDeletion(uid);
            try { return original.Invoke((object?[]?)args); }
            catch
            {
                if (marked) _administrativeDeletionRoots.Remove(uid);
                throw;
            }
        }, original.InvokeParameterTypes, original.InvokeOptionalParameters, original.InvokeReturnType);
    }

    private IEnumerable<string> ListAdministrativeDeletionPaths(EntityUid _) => Enumerable.Empty<string>();
}
