using System.Linq;
using System.Numerics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.Botany.UI;

/// <summary>Reserves fixed controls first. A flexible search field must not steal
/// measurement space from its clear button, the node count or the center action.</summary>
internal sealed class AnalyzerFlexibleRow : BoxContainer
{
    public Action<float>? BeforeMeasureWidth;

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        BeforeMeasureWidth?.Invoke(availableSize.X);
        var visible = Children.Where(c => c.Visible).ToArray();
        var separation = (SeparationOverride ?? 0) * Math.Max(0, visible.Length - 1);
        var remaining = Math.Max(0, availableSize.X - separation);
        var desired = new Vector2(separation, 0);
        foreach (var child in visible)
        {
            if (child.HorizontalExpand)
                continue;
            child.Measure(new Vector2(remaining, availableSize.Y));
            desired.X += child.DesiredSize.X;
            desired.Y = Math.Max(desired.Y, child.DesiredSize.Y);
            remaining = Math.Max(0, remaining - child.DesiredSize.X);
        }

        var flexible = visible.Count(c => c.HorizontalExpand);
        foreach (var child in visible)
        {
            if (!child.HorizontalExpand)
                continue;
            child.Measure(new Vector2(remaining / flexible, availableSize.Y));
            desired.X += child.DesiredSize.X;
            desired.Y = Math.Max(desired.Y, child.DesiredSize.Y);
            remaining = Math.Max(0, remaining - child.DesiredSize.X);
            flexible--;
        }
        return desired;
    }
}

/// <summary>Wrap the characteristic name only after the actual value/delta widths are known.
/// Normally all three columns fit on one line; long readings move the delta below the value.
/// Exceptionally wide values take a second full-width line rather than clipping.</summary>
internal sealed class SelectorReadingRow : Container
{
    private const float Gap = 4;
    // Reserve five monospaced digits for the signed difference in ordinary rows.
    private const float DeltaColumnWidth = 45;
    private readonly bool _numeric;
    private readonly RichTextLabel _title;
    private readonly Label _value;
    private readonly Label _delta;

    public SelectorReadingRow(RichTextLabel title, Label value, Label delta, bool numeric)
    {
        _numeric = numeric;
        _title = title;
        _value = value;
        _delta = delta;
        AddChild(title);
        AddChild(value);
        AddChild(delta);
    }

    private readonly record struct Parts(Vector2 Title, Vector2 Value, Vector2 Delta,
        bool Inline, bool TitleAbove, float NumbersWidth, float NumbersHeight);

    private Parts Layout(float width)
    {
        var unlimited = new Vector2(float.PositiveInfinity);
        _value.Measure(unlimited);
        _delta.Measure(unlimited);
        var value = _value.DesiredSize;
        var delta = _delta.Visible ? _delta.DesiredSize : Vector2.Zero;
        _title.Measure(unlimited);
        var captionWidth = _title.DesiredSize.X;
        var columnWidth = _numeric ? Math.Max(DeltaColumnWidth, delta.X) : 0;
        var inlineWidth = value.X + (columnWidth > 0 ? Gap + columnWidth : 0);
        var inline = captionWidth + Gap + inlineWidth <= width;
        var numberWidth = inline ? inlineWidth : Math.Max(value.X, delta.X);
        var numberHeight = inline ? Math.Max(value.Y, delta.Y) : value.Y + delta.Y;
        var above = captionWidth + Gap + numberWidth > width;
        var titleWidth = above ? width : Math.Max(0, width - Gap - numberWidth);
        _title.Measure(new Vector2(titleWidth, float.PositiveInfinity));
        return new(_title.DesiredSize, value, delta, inline, above, numberWidth, numberHeight);
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var p = Layout(availableSize.X);
        return new Vector2(
            p.TitleAbove ? Math.Max(p.Title.X, p.NumbersWidth) : p.Title.X + Gap + p.NumbersWidth,
            p.TitleAbove ? p.Title.Y + p.NumbersHeight : Math.Max(p.Title.Y, p.NumbersHeight));
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        var p = Layout(finalSize.X);
        var numbersY = p.TitleAbove ? p.Title.Y : 0;
        var numbersX = Math.Max(0, finalSize.X - p.NumbersWidth);
        var titleWidth = p.TitleAbove ? finalSize.X : Math.Max(0, numbersX - Gap);
        _title.Arrange(UIBox2.FromDimensions(Vector2.Zero, new Vector2(titleWidth, p.Title.Y)));
        var valueX = p.Inline ? numbersX : Math.Max(0, finalSize.X - p.Value.X);
        _value.Arrange(UIBox2.FromDimensions(new Vector2(valueX, numbersY), p.Value));
        if (_delta.Visible)
            _delta.Arrange(UIBox2.FromDimensions(
                new Vector2(Math.Max(0, finalSize.X - p.Delta.X), p.Inline ? numbersY : numbersY + p.Value.Y),
                p.Delta));
        return finalSize;
    }
}
