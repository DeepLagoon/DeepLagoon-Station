using System;
using Content.Shared.Botany.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Network;

namespace Content.Shared.Botany.Systems;

/// <summary>Logical ownership swap of two already prepared tray children. Never creates,
/// moves, dirties or deletes entities while the debit is reversible.</summary>
public sealed partial class SelectorTrayFieldsSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;

    public bool TryCompareExchange(EntityUid tray, PlantTrayComponent expectedTray,
        EntityUid from, PlantHolderComponent fromHolder, TimeSpan expectedFromNext,
        EntityUid to, PlantHolderComponent toHolder, TimeSpan expectedToNext,
        TimeSpan newFromNext, TimeSpan newToNext)
    {
        if (!_net.IsServer || from == to || !Live(tray) || !Live(from) || !Live(to) ||
            !TryComp<PlantTrayComponent>(tray,out var current) || !ReferenceEquals(current,expectedTray) ||
            current.PlantEntity != from || Transform(from).ParentUid != tray || Transform(to).ParentUid != tray ||
            !TryComp<PlantHolderComponent>(from,out var oldHolder) || !ReferenceEquals(oldHolder,fromHolder) ||
            !TryComp<PlantHolderComponent>(to,out var newHolder) || !ReferenceEquals(newHolder,toHolder))
            return false;
        return CompareFields(current,from,oldHolder,expectedFromNext,to,newHolder,expectedToNext,newFromNext,newToNext);
    }

    internal static bool CompareFields(PlantTrayComponent current,EntityUid from,PlantHolderComponent oldHolder,
        TimeSpan expectedFromNext,EntityUid to,PlantHolderComponent newHolder,TimeSpan expectedToNext,
        TimeSpan newFromNext,TimeSpan newToNext)
    {
        if (from==to || ReferenceEquals(oldHolder,newHolder) || current.PlantEntity!=from ||
            oldHolder.NextUpdate!=expectedFromNext || newHolder.NextUpdate!=expectedToNext)
            return false;
        // Pure assignments: no synchronous EntityDirtied, EntityTerminating or transform callback.
        current.PlantEntity = to;
        oldHolder.NextUpdate = newFromNext;
        newHolder.NextUpdate = newToNext;
        return true;
    }

    public void Publish(EntityUid tray, PlantTrayComponent expected, EntityUid plant, PlantHolderComponent holder)
    {
        if (!_net.IsServer || !Live(tray) || !Live(plant) ||
            !TryComp<PlantTrayComponent>(tray,out var actual) || !ReferenceEquals(actual,expected) ||
            actual.PlantEntity != plant || !TryComp<PlantHolderComponent>(plant,out var current) || !ReferenceEquals(current,holder))
            return;
        Dirty(tray, actual);
        Dirty(plant, current);
    }

    private bool Live(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);
}
