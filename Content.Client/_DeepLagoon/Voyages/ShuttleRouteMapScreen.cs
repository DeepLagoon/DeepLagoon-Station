using Content.Shared._DeepLagoon.Voyages;
using System.Linq;
using System.Numerics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._DeepLagoon.Voyages;

/// <summary>Separate shuttle-console view over the expedition route graph; the sector map is independent.</summary>
public sealed class ShuttleRouteMapScreen : DefaultWindow
{
    public NetEntity? Console { get; private set; }
    public VoyagePrototype Model { get; } = new();
    public VoyageMapControl Map { get; }
    public event Action? RequestRefresh;

    public ShuttleRouteMapScreen()
    {
        Title = "Консоль транспортных портов";
        MinSize = new Vector2(800, 600);
        SetSize = new Vector2(1000, 700);

        var root = Column(10);
        Contents.AddChild(root);

        Model.UseServer();
        Map = new VoyageMapControl(Model)
        {
            ShowDemand = false,
            HorizontalExpand = true,
            VerticalExpand = true,
        };

        var tools = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            HorizontalExpand = true,
            SeparationOverride = 8,
        };
        var center = new Button { Text = "Центр", HorizontalExpand = true };
        var all = new Button { Text = "Весь сектор", HorizontalExpand = true };
        var refresh = new Button { Text = "Обновить", HorizontalExpand = true };
        center.OnPressed += _ => Map.CenterOnPlayer();
        all.OnPressed += _ => Map.ShowSector();
        refresh.OnPressed += _ => RequestRefresh?.Invoke();
        tools.AddChild(center);
        tools.AddChild(all);
        tools.AddChild(refresh);
        root.AddChild(tools);
        root.AddChild(Map);
    }

    public void UpdateState(ShuttleRouteMapSnapshot snapshot)
    {
        Model.Apply(snapshot);
        Map.Selected = snapshot.Selected.Length > 0 ? snapshot.Selected : Model.PlayerSector;
        Map.Planned = snapshot.Flights
            .Where(flight => flight.Id == snapshot.PlayerFlight)
            .SelectMany(flight => flight.Stops)
            .ToArray();
    }

    public void RequestUpdate() => RequestRefresh?.Invoke();

    private static BoxContainer Column(int separation) => new() { Orientation = BoxContainer.LayoutOrientation.Vertical, HorizontalExpand = true, SeparationOverride = separation };
    private static BoxContainer Row() => new() { Orientation = BoxContainer.LayoutOrientation.Horizontal, HorizontalExpand = true, SeparationOverride = 8 };
}
