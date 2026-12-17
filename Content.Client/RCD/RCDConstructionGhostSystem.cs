using System.Diagnostics.CodeAnalysis;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.Mech;
using Content.Shared.RCD;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Robust.Client.Placement;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client.RCD;

public sealed partial class RCDConstructionGhostSystem : EntitySystem
{
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private RCDSystem _rcdSystem = default!;
    [Dependency] private SharedMechEngineeringToolsSystem _engineering = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlacementManager _placementManager = default!;

    private string _placementMode = typeof(AlignRCDConstruction).Name;
    private Direction _placementDirection = default;

    internal bool TryGetPreviewTool(EntityUid? player, out EntityUid tool, out EntityUid origin,
        [NotNullWhen(true)] out RCDComponent? rcd)
    {
        tool = default;
        origin = default;
        rcd = null;
        if (player is not { } actor)
            return false;

        if (_engineering.TryGetPreviewChassis(actor, out _))
            return _engineering.TryGetMountedPreviewTool(actor, out origin, out tool, out rcd) && _prototypes.HasIndex(rcd.ProtoId);

        if (!TryComp<HandsComponent>(actor, out var hands) || hands.ActiveHand?.HeldEntity is not { } held ||
            HasComp<MechEngineeringPoweredToolComponent>(held) || !TryComp(held, out rcd) || !_prototypes.HasIndex(rcd.ProtoId))
            return false;

        tool = held;
        origin = actor;
        return true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Get current placer data
        var placerEntity = _placementManager.CurrentPermission?.MobUid;
        var placerProto = _placementManager.CurrentPermission?.EntityType;
        var placerIsRCD = _placementManager.CurrentPermission?.PlacementOption == _placementMode;

        // Exit if erasing or the current placer is not an RCD (build mode is active)
        if (_placementManager.Eraser || (placerEntity != null && !placerIsRCD))
            return;

        var player = _playerManager.LocalSession?.AttachedEntity;
        if (!TryGetPreviewTool(player, out var tool, out var origin, out var rcd))
        {
            // Clear the preview on tool switch, ejection, deletion or loss of PVS.
            if (placerIsRCD)
                _placementManager.Clear();

            return;
        }

        var selectedMountedTool = tool != placerEntity && origin != player;
        if (!selectedMountedTool && _placementDirection != _placementManager.Direction)
        {
            _placementDirection = _placementManager.Direction;
            RaiseNetworkEvent(new RCDConstructionGhostRotationEvent(GetNetEntity(tool), _placementDirection));
        }

        // If the placer has not changed, exit
        _rcdSystem.UpdateCachedPrototype(tool, rcd);

        if (tool == placerEntity && rcd.CachedPrototype.Prototype == placerProto)
            return;

        // Create a new placer
        var newObjInfo = new PlacementInformation
        {
            MobUid = tool,
            PlacementOption = _placementMode,
            EntityType = rcd.CachedPrototype.Prototype,
            Range = (int) Math.Ceiling(SharedInteractionSystem.InteractionRange),
            IsTile = (rcd.CachedPrototype.Mode == RcdMode.ConstructTile),
            UseEditorContext = false,
        };

        _placementManager.Clear();
        _placementManager.BeginPlacing(newObjInfo);
        if (selectedMountedTool)
        {
            _placementDirection = rcd.ConstructionDirection;
            _placementManager.Direction = _placementDirection;
        }
    }
}
