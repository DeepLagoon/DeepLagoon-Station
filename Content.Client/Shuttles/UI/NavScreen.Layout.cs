using Robust.Client.UserInterface.Controls;

namespace Content.Client.Shuttles.UI;

public sealed partial class NavScreen
{
    private void InitializePinnedControls()
    {
        var column = new BoxContainer { Orientation = LayoutOrientation.Vertical, VerticalExpand = true, MinWidth = 240, MaxWidth = 240 };
        if (NavRadar.Parent != null) NavRadar.Parent.MinWidth = 160;
        DampenerModeButtons.Orphan();
        DampenerModeButtons.Orientation = LayoutOrientation.Vertical;
        DampenerModeButtons.VerticalExpand = false;
        column.AddChild(DampenerModeButtons);
        WeaponControlsToggle.Orphan();
        column.AddChild(WeaponControlsToggle);
        NavigationScroll.Orphan();
        NavigationScroll.MinWidth = 0; NavigationScroll.MaxWidth = float.PositiveInfinity;
        column.AddChild(NavigationScroll);
        AddChild(column);
    }
}
