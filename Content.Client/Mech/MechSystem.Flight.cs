using Content.Client.Stylesheets;
using Content.Shared.Input;
using Content.Shared.Mech.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Client.Mech;

public sealed partial class MechSystem
{
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IUserInterfaceManager _interface = default!;
    [Dependency] private SharedPhysicsSystem _hudPhysics = default!;
    [Dependency] private IGameTiming _hudTiming = default!;

    private const string FlightContext = "mech-flight";
    private PanelContainer? _hud;
    private Label? _hudText;
    private float _hudRefresh;
    private string? _previousContext;
    internal bool RadarDetailed { get; set; }

    private void InitializeFlightControls()
    {
        var context = _input.Contexts.New(FlightContext, "common");
        context.AddFunction(ContentKeyFunctions.ShuttleStrafeUp);
        context.AddFunction(ContentKeyFunctions.ShuttleStrafeDown);
        context.AddFunction(ContentKeyFunctions.ShuttleStrafeLeft);
        context.AddFunction(ContentKeyFunctions.ShuttleStrafeRight);
        context.AddFunction(ContentKeyFunctions.ShuttleRotateLeft);
        context.AddFunction(ContentKeyFunctions.ShuttleRotateRight);
        context.AddFunction(ContentKeyFunctions.ShuttleBrake);
        context.AddFunction(ContentKeyFunctions.ActivateItemInWorld);
        context.AddFunction(ContentKeyFunctions.AltActivateItemInWorld);
        context.AddFunction(ContentKeyFunctions.MovePulledObject);
    }

    public override void Shutdown()
    {
        UpdateFlightContext(false);
        _input.Contexts.Remove(FlightContext);
        _hud?.Dispose();
        base.Shutdown();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (_players.LocalEntity is not { } player ||
            !TryComp<MechPilotComponent>(player, out var pilot) ||
            !TryComp<MechComponent>(pilot.Mech, out var mech) || mech.Broken ||
            mech.PilotSlot.ContainedEntity != player)
        {
            UpdateFlightContext(false);
            _hud?.Dispose();
            _hud = null;
            _hudText = null;
            _hudRefresh = 0f;
            return;
        }

        TryComp<MechSpaceFlightComponent>(pilot.Mech, out var flight);
        var active = flight is { Active: true };
        UpdateFlightContext(active);
        if (_hud == null)
        {
            _hudText = new Label { Margin = new Thickness(8, 4) };
            _hud = new PanelContainer
            {
                Margin = new Thickness(0, 52, 0, 0),
                MouseFilter = Control.MouseFilterMode.Ignore,
                StyleClasses = { StyleNano.StyleClassTransparentBorderedWindowPanel },
            };
            _hud.AddChild(_hudText);
            _interface.StateRoot.AddChild(_hud);
            LayoutContainer.SetAnchorPreset(_hud, LayoutContainer.LayoutPreset.CenterTop);
            LayoutContainer.SetGrowHorizontal(_hud, LayoutContainer.GrowDirection.Both);
        }

        _hudRefresh -= frameTime;
        if (_hudRefresh > 0f)
            return;

        _hudRefresh = 0.1f;
        var powered = mech.BatterySlot.ContainedEntity != null && mech.Energy > 0 && !mech.IsPowerDisabled(_hudTiming.CurTime);
        var braking = powered && active && (flight!.HeldButtons & ShuttleButtons.Brake) != 0;
        _hudText!.Text = Loc.GetString("mech-pilot-hud",
            ("integrity", mech.Integrity.Int()), ("integrity-max", mech.MaxIntegrity.Int()),
            ("integrity-percent", mech.MaxIntegrity > 0 ? MathF.Round(100 * mech.Integrity.Float() / mech.MaxIntegrity.Float()) : 0),
            ("energy", mech.Energy.Int()), ("energy-max", mech.MaxEnergy.Int()),
            ("energy-percent", mech.MaxEnergy > 0 ? MathF.Round(100 * mech.Energy.Float() / mech.MaxEnergy.Float()) : 0),
            ("speed", MathF.Round(_hudPhysics.GetMapLinearVelocity(pilot.Mech).Length(), 1)),
            ("mode", Loc.GetString(active ? "mech-flight-mode-space" : "mech-flight-mode-infantry")),
            ("assist", Loc.GetString(!powered ? (active ? "mech-flight-assist-emergency" : "mech-flight-assist-off") : braking ? "mech-flight-assist-braking" :
                "mech-flight-assist-stabilizing")));
    }

    private void UpdateFlightContext(bool active)
    {
        var current = _input.Contexts.ActiveContext.Name;
        if (active && current == "human")
        {
            _previousContext = current;
            _input.Contexts.SetActiveContext(FlightContext);
        }
        else if (!active && current == FlightContext)
        {
            _input.Contexts.SetActiveContext(_previousContext ?? "human");
            _previousContext = null;
        }
    }
}
