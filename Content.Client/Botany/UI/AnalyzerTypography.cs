using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client.Botany.UI;

/// <summary>Scoped typography for the analyzer, detached bank and selector.
/// The engine has no supported descendant selector, so mark only actual local text controls.</summary>
internal static class AnalyzerTypography
{
    internal static void Apply(Control control)
    {
        if (control is Label or RichTextLabel && control.Parent is not Button &&
            !control.HasStyleClass("AnalyzerTypography"))
            control.AddStyleClass("AnalyzerTypography");

        if (!string.IsNullOrWhiteSpace(control.ToolTip) && control.TooltipSupplier == null)
            UseTooltip(control);

        foreach (var child in control.Children)
            Apply(child);
    }

    internal static void UseTooltip(Control control)
    {
        control.TooltipSupplier = sender =>
        {
            if (string.IsNullOrWhiteSpace(sender.ToolTip))
                return null;
            var tooltip = new Tooltip
            {
                Text = sender.ToolTip,
                Tracking = sender.TrackingTooltip,
                MaxWidth = 340,
            };
            tooltip.SetOnlyStyleClass("AnalyzerTooltip");
            Apply(tooltip);
            return tooltip;
        };
    }
}
