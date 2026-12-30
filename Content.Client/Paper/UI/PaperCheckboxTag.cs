using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared.Paper;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.RichText;
using Robust.Shared.Utility;

namespace Content.Client.Paper.UI;

public sealed class PaperCheckboxTag() : PaperCheckboxMarkup(false);
public sealed class PaperCheckedTag() : PaperCheckboxMarkup(true);

public abstract class PaperCheckboxMarkup(bool marked) : IMarkupTagHandler
{
    public string Name => marked ? "checked" : "checkbox";

    public string TextBefore(MarkupNode node) => node.Attributes.ContainsKey(PaperFields.OffsetAttribute) ? " " : "";

    public bool TryCreateControl(MarkupNode node, [NotNullWhen(true)] out Control? control)
    {
        control = null;
        if (!node.Attributes.TryGetValue(PaperFields.OffsetAttribute, out var index) ||
            !index.TryGetLong(out var offset))
            return false;

        control = new PaperCheckboxControl((int) offset, marked);
        return true;
    }
}

internal sealed class PaperCheckboxControl : BaseButton
{
    public readonly int Offset;
    public readonly bool Marked;

    public PaperCheckboxControl(int offset, bool marked)
    {
        Offset = offset;
        Marked = marked;
        SetSize = new Vector2(19, 19);
        // The server updates the mark through the document. Never toggle locally.
        Mode = ActionMode.Press;
        MuteSounds = true;
    }

    public void UpdateAccess(bool locked, bool certified)
    {
        Disabled = locked || certified && Marked;
        DefaultCursorShape = Disabled ? CursorShape.Arrow : CursorShape.Hand;
        ToolTip = Loc.GetString(locked ? "paper-tamper-proof-modified-message"
            : Disabled ? "dl-paper-checkbox-certified"
            : Marked ? "dl-paper-checkbox-uncheck"
            : certified ? "dl-paper-checkbox-permanent"
            : "dl-paper-checkbox-check");
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var hover = DrawMode is DrawModeEnum.Hover or DrawModeEnum.Pressed;
        var center = new Vector2(PixelWidth, PixelHeight) / 2;
        var half = new Vector2(7 * UIScale);
        var box = new UIBox2(center - half, center + half);
        handle.DrawRect(box, hover ? Color.FromHex("#D8EBFA") : Color.FromHex("#F7F9FA"));
        handle.DrawRect(box, hover ? Color.FromHex("#1765A1") : Color.FromHex("#526072"), filled: false);
        if (!Marked)
            return;

        var ink = Color.FromHex("#184976");
        var corner = center + new Vector2(-1, 4) * UIScale;
        for (var y = 0; y < 1.5f * UIScale; y++)
        {
            var shift = new Vector2(0, -y);
            handle.DrawLine(center + new Vector2(-5, 0) * UIScale + shift, corner + shift, ink);
            handle.DrawLine(corner + shift, center + new Vector2(6, -5) * UIScale + shift, ink);
        }
    }
}
