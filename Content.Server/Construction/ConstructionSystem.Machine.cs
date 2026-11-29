using System.Linq; // Frontier
using Content.Server.Construction.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Construction.Prototypes;
using Content.Shared.Tag;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes; // Frontier
using Robust.Shared.Utility;

namespace Content.Server.Construction;

public sealed partial class ConstructionSystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!; // Frontier
    private void InitializeMachines()
    {
        SubscribeLocalEvent<MachineComponent, ComponentInit>(OnMachineInit);
        SubscribeLocalEvent<MachineComponent, MapInitEvent>(OnMachineMapInit);
    }

    private void OnMachineInit(EntityUid uid, MachineComponent component, ComponentInit args)
    {
        component.BoardContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.BoardContainerName);
        component.PartContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.PartContainerName);
    }

    private void OnMachineMapInit(EntityUid uid, MachineComponent component, MapInitEvent args)
    {
        CreateBoardAndStockParts(uid, component);
        RefreshParts(uid, component); // Frontier: get initial upgrade values
    }

    internal void RestoreMachineParts(EntityUid uid)
    {
        if (TryComp<MachineComponent>(uid, out var machine))
        {
            CreateBoardAndStockParts(uid, machine, restoreMissingParts: true);
            RefreshParts(uid, machine);
        }

        if (TryComp<ComputerComponent>(uid, out var computer))
            CreateComputerBoard((uid, computer));
    }

    private void CreateBoardAndStockParts(EntityUid uid, MachineComponent component, bool restoreMissingParts = false)
    {
        // Entity might not be initialized yet.
        var boardContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.BoardContainerName);
        var partContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.PartContainerName);

        if (string.IsNullOrEmpty(component.Board))
            return;

        // Ordinary MapInit must not replace saved inventories. Parking explicitly
        // repairs completed machines: old snapshots can contain the board and
        // upgrade parts while missing required industrial components/materials.
        if (boardContainer.ContainedEntities.Count > 0 && !restoreMissingParts)
            return;

        var xform = Transform(uid);
        var previousPartCount = partContainer.ContainedEntities.Count;
        EntityUid? board = boardContainer.ContainedEntities.FirstOrDefault();
        if (boardContainer.ContainedEntities.Count == 0 &&
            !TrySpawnInContainer(component.Board, uid, MachineFrameComponent.BoardContainerName, out board))
        {
            throw new Exception($"Couldn't insert board with prototype {component.Board} to machine with prototype {Prototype(uid)?.ID ?? "N/A"}!");
        }

        if (!TryComp<MachineBoardComponent>(board, out var machineBoard))
        {
            throw new Exception($"Entity with prototype {component.Board} doesn't have a {nameof(MachineBoardComponent)}!");
        }

        foreach (var (stackType, amount) in machineBoard.StackRequirements)
        {
            var present = partContainer.ContainedEntities.Where(part => TryComp<Content.Shared.Stacks.StackComponent>(part, out var stack) && stack.StackTypeId == stackType)
                .Sum(part => Comp<Content.Shared.Stacks.StackComponent>(part).Count);
            if (present >= amount) continue;
            var stack = _stackSystem.Spawn(amount - present, stackType, xform.Coordinates);
            if (!_container.Insert(stack, partContainer))
                throw new Exception($"Couldn't insert machine material of type {stackType} to machine with prototype {Prototype(uid)?.ID ?? "N/A"}");
        }

        foreach (var (compName, info) in machineBoard.ComponentRequirements)
        {
            var type = Factory.GetRegistration(compName).Type;
            var present = partContainer.ContainedEntities.Where(part => EntityManager.HasComponent(part, type))
                .Sum(part => TryComp<Content.Shared.Stacks.StackComponent>(part, out var stack) ? stack.Count : 1);
            for (var i = present; i < info.Amount; i++)
            {
                if(!TrySpawnInContainer(info.DefaultPrototype, uid, MachineFrameComponent.PartContainerName, out _))
                    throw new Exception($"Couldn't insert machine component part with default prototype '{compName}' to machine with prototype {Prototype(uid)?.ID ?? "N/A"}");
            }
        }

        foreach (var (tagName, info) in machineBoard.TagRequirements)
        {
            var present = partContainer.ContainedEntities.Where(part => EntityManager.System<TagSystem>().HasTag(part, tagName))
                .Sum(part => TryComp<Content.Shared.Stacks.StackComponent>(part, out var stack) ? stack.Count : 1);
            for (var i = present; i < info.Amount; i++)
            {
                if(!TrySpawnInContainer(info.DefaultPrototype, uid, MachineFrameComponent.PartContainerName, out _))
                    throw new Exception($"Couldn't insert machine component part with default prototype '{tagName}' to machine with prototype {Prototype(uid)?.ID ?? "N/A"}");
            }
        }

        // Frontier: keep separate lists for upgradeable parts
        foreach (var (part, amount) in machineBoard.Requirements)
        {
            // Mono - PartOverrides
            var partProto = component.PartOverrides.ContainsKey(part)
                ? component.PartOverrides[part]
                : _prototypeManager.Index<MachinePartPrototype>(part).StockPartPrototype;
            var present = partContainer.ContainedEntities
                .Where(entity => TryComp<MachinePartComponent>(entity, out var installed) && installed.PartType == part)
                .Sum(entity => TryComp<Content.Shared.Stacks.StackComponent>(entity, out var stack) ? stack.Count : 1);
            for (var i = present; i < amount; i++)
            {
                var p = Spawn(partProto, xform.Coordinates);

                if (!_container.Insert(p, partContainer))
                    throw new Exception($"Couldn't insert machine part of type {part} to machine with prototype {partProto.ToString() ?? "N/A"}!");
            }
        }
        // End Frontier: keep separate lists for upgradeable parts

        if (restoreMissingParts && partContainer.ContainedEntities.Count > previousPartCount)
            Log.Info($"Restored {partContainer.ContainedEntities.Count - previousPartCount} missing stock parts on {ToPrettyString(uid)}.");

        // Mono
        if (component.PartOverrides.Count > 0)
            RefreshParts(uid, component);
    }
}
