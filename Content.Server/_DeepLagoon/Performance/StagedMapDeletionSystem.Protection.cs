using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._NF.Bank;
using Content.Server.StationEvents.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class StagedMapDeletionSystem
{
    // Reused scratch storage. Never cache this census across a destructive
    // callback: it can attach a mind, move a body or admit another shuttle.
    private readonly HashSet<EntityUid> _retirementProtection = new();
    private readonly List<(EntityUid Uid, LinkedLifecycleGridParentComponent Links)> _retirementLinks = new();

    private void ProtectRetirementAncestry(EntityUid? entity)
    {
        var depth = 0;
        while (entity is { } uid && uid.IsValid() && !TerminatingOrDeleted(uid))
        {
            if (++depth > 512) throw new InvalidOperationException("Protected transform ancestry exceeds 512 entities");
            if (!_retirementProtection.Add(uid)) return;
            if (!TryComp<TransformComponent>(uid, out var transform))
                throw new InvalidOperationException($"Protected entity {uid} has no transform");
            entity = transform.ParentUid;
        }
    }

    private void RefreshRetirementProtection(EntityUid root)
    {
        _retirementProtection.Clear();
        var actors = AllEntityQuery<ActorComponent>();
        while (actors.MoveNext(out var uid, out _)) ProtectRetirementAncestry(uid);
        var containers = AllEntityQuery<MindContainerComponent>();
        while (containers.MoveNext(out var uid, out var container))
            if (container.HasMind) ProtectRetirementAncestry(uid);
        var minds = AllEntityQuery<MindComponent>();
        while (minds.MoveNext(out var mind))
        {
            ProtectRetirementAncestry(mind.OwnedEntity);
            ProtectRetirementAncestry(mind.VisitingEntity);
            ProtectRetirementAncestry(mind.LastMob);
            if (mind.OriginalOwnedEntity is { } original && TryGetEntity(original, out var originalBody))
                ProtectRetirementAncestry(originalBody);
        }
        var characters = AllEntityQuery<BankCharacterComponent>();
        while (characters.MoveNext(out var uid, out _)) ProtectRetirementAncestry(uid);
        var recovery = AllEntityQuery<RecoveryBodyComponent>();
        while (recovery.MoveNext(out var uid, out var body))
            if (body.User != Guid.Empty) ProtectRetirementAncestry(uid);

        var ships = AllEntityQuery<ShipOwnershipComponent>();
        while (ships.MoveNext(out var uid, out _))
        {
            // An explicitly retired empty ship may be a sold/parked original.
            // Ownership must still protect ships inside a retiring map, and
            // ships elsewhere reached through LinkedLifecycleGrid callbacks.
            if (uid != root) ProtectRetirementAncestry(uid);
        }
        var flights = AllEntityQuery<FTLComponent>();
        while (flights.MoveNext(out var uid, out var flight))
        {
            if (TerminatingOrDeleted(uid) || flight.State is not (FTLState.Starting or FTLState.Travelling or FTLState.Arriving)) continue;
            ProtectRetirementAncestry(uid);
            var target = flight.TargetCoordinates;
            if (TerminatingOrDeleted(target.EntityId)) continue;
            ProtectRetirementAncestry(target.EntityId);
            // Map-relative destinations can land on a queued grid at that point.
            if (_maps.TryFindGridAt(_transform.ToMapCoordinates(target), out var grid, out _))
                ProtectRetirementAncestry(grid);
        }

        _retirementLinks.Clear();
        var links = AllEntityQuery<LinkedLifecycleGridParentComponent>();
        while (links.MoveNext(out var uid, out var component))
            if (!TerminatingOrDeleted(uid)) _retirementLinks.Add((uid, component));
        // Deleting a master can synchronously delete a grid outside its transform
        // subtree. Propagate protection backwards through the complete cascade,
        // including linked cycles and a master nested under another branch.
        bool changed;
        do
        {
            changed = false;
            foreach (var (uid, component) in _retirementLinks)
            {
                if (_retirementProtection.Contains(uid)) continue;
                foreach (var linked in component.LinkedEntities)
                {
                    if (!_retirementProtection.Contains(linked)) continue;
                    ProtectRetirementAncestry(uid);
                    changed = true;
                    break;
                }
            }
        } while (changed);
    }

    private bool IsRetirementDescendant(EntityUid entity, EntityUid root)
    {
        for (var depth = 0; depth < 512 && !TerminatingOrDeleted(entity); depth++)
        {
            if (entity == root) return true;
            if (!TryComp<TransformComponent>(entity, out var transform)) return false;
            entity = transform.ParentUid;
        }
        return false;
    }

    private bool HasPendingAncestor(EntityUid entity)
    {
        for (var depth = 0; depth < 512 && !TerminatingOrDeleted(entity); depth++)
        {
            if (_roots.Contains(entity)) return true;
            if (!TryComp<TransformComponent>(entity, out var transform) || !transform.ParentUid.IsValid()) return false;
            entity = transform.ParentUid;
        }
        return false;
    }

    private void Defer(Removal removal, string reason)
    {
        _pending.Enqueue(_pending.Dequeue());
        _deferredThisUpdate.Add(removal.Root);
        removal.RetryAt = _timing.CurTime + TimeSpan.FromSeconds(1);
        if (TryComp<MapComponent>(removal.Root, out var map)) _maps.SetPaused(map.MapId, false);
        if (TryComp<FTLDestinationComponent>(removal.Root, out var destination) && destination.Enabled)
        {
            destination.Enabled = false;
            Dirty(removal.Root, destination);
        }
        if (_deferredRoots.Add(removal.Root))
            Log.Warning($"Deferred map retirement: root={removal.Root} reason={reason} removed_branches={removal.Branches} pending={PendingCount} deferred={DeferredCount}");
    }
}
