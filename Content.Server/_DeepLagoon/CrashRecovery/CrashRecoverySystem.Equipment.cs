using System.Linq;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Hands.Components;
using Content.Server.Hands.Systems;
using Content.Shared._Goobstation.Clothing.Components;
using Content.Shared._Goobstation.Clothing.Systems;
using Content.Server.Storage.Components;
using Content.Server._DeepLagoon.Modsuits;
using Robust.Shared.Containers;

namespace Content.Server._DeepLagoon.CrashRecovery;

public sealed partial class CrashRecoverySystem
{
    /// <summary>Map-initialized snapshots skip MapInit. Their runtime actions still need rebuilding.</summary>
    public void RepairRecoveredEquipment(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid)) return;
        if (TryComp<ToggleableClothingComponent>(uid, out var clothing))
            EntityManager.System<ToggleableClothingSystem>().RestoreRuntimeState((uid, clothing));
        if (TryComp<SealableClothingControlComponent>(uid, out var seal))
            EntityManager.System<SharedSealableClothingSystem>().RestoreRuntimeState((uid, seal));
        if (TryComp<ModControlComponent>(uid, out var mod))
            EntityManager.System<ModSystem>().RestoreRuntimeState((uid, mod));
    }

    /// <summary>Register the existing anatomical hands; never fabricate a limb or discard held items.</summary>
    public int RepairRecoveredHands(EntityUid body)
    {
        if (TerminatingOrDeleted(body) || !HasComp<BodyComponent>(body)) return 0;
        var bodies = EntityManager.System<SharedBodySystem>();
        var handsSystem = EntityManager.System<HandsSystem>();
        var repaired = 0;
        foreach (var (uid, part) in bodies.GetBodyChildren(body))
        {
            if (part.PartType != BodyPartType.Hand || !part.Enabled || part.Body != body ||
                !bodies.TryGetParentBodyPart(uid, out _, out var parent) || !parent.Enabled ||
                bodies.GetParentPartAndSlotOrNull(uid) is not { } slot) continue;
            var hands = EnsureComp<HandsComponent>(body);
            var id = SharedBodySystem.GetPartSlotContainerId(slot.Slot);
            var before = hands.Count;
            var side = part.Symmetry switch
            {
                BodyPartSymmetry.Left => HandLocation.Left,
                BodyPartSymmetry.Right => HandLocation.Right,
                _ => HandLocation.Middle,
            };
            handsSystem.AddHand(body, id, side, hands);
            repaired += hands.Count - before;
        }
        return repaired;
    }

    private EntityUid RecoveryEscrow(Bundle bundle)
    {
        if (bundle.Crate is { } existing && !TerminatingOrDeleted(existing)) return existing;
        var crate = Spawn("CrateGenericSteel", Transform(bundle.Body).Coordinates);
        bundle.Crate = crate;
        EntityManager.System<MetaDataSystem>().SetEntityName(crate, "Восстановленное имущество: " + Name(bundle.Body));
        RegisterEscrow(crate, bundle.Body);
        var escrow = EnsureComp<RecoveryEscrowComponent>(crate);
        escrow.User = bundle.User; escrow.Profile = bundle.DestinationProfile;
        return crate;
    }

    private void PlaceInRecoveryEscrow(Bundle bundle, EntityUid uid, string[] path)
    {
        var crate = RecoveryEscrow(bundle);
        Comp<RecoveryEscrowComponent>(crate).ReturnPaths[uid] = path;
        if (_containers.Insert(uid, Comp<EntityStorageComponent>(crate).Contents)) return;
        _transform.SetCoordinates(uid, Transform(bundle.Body).Coordinates);
        _transform.AttachToGridOrMap(uid);
        Log.Warning($"Recovered item {uid} was placed beside its owner after crate insertion was rejected.");
    }

    private IEnumerable<EntityUid> AnatomyTree(EntityUid uid)
    {
        var pending = new Stack<EntityUid>(); pending.Push(uid);
        while (pending.TryPop(out var next))
        {
            yield return next;
            var children = Transform(next).ChildEnumerator;
            while (children.MoveNext(out var child)) pending.Push(child);
        }
    }

    /// <summary>Amputation can detach descendants too. Escrow every displaced root, never delete it.</summary>
    private bool PreserveDisplacedAnatomy(Bundle bundle, EntityUid original, BaseContainer container)
    {
        var before = AnatomyTree(original).ToHashSet();
        if (!_containers.Remove(original, container, force: true)) return false;
        foreach (var uid in before.Where(uid => !TerminatingOrDeleted(uid) &&
                     (uid == original || !before.Contains(Transform(uid).ParentUid))))
        {
            EnsureComp<RecoveryPreservedAnatomyComponent>(uid);
            PlaceInRecoveryEscrow(bundle, uid, []);
        }
        return true;
    }
}

/// <summary>Displaced spawn anatomy is property in escrow, rather than a new automatic implant claim.</summary>
[RegisterComponent]
public sealed partial class RecoveryPreservedAnatomyComponent : Component;
