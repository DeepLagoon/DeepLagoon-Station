using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared.Paper;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.RichText;
using Robust.Shared.Input;
using Robust.Shared.Utility;

namespace Content.Client.Paper.UI;

public sealed class PaperFieldTag : IMarkupTagHandler
{
    public string Name => "field";

    // Give each control its own wrap point, including adjacent fields.
    public string TextBefore(MarkupNode node) => node.Attributes.ContainsKey(PaperFields.OffsetAttribute) ? " " : "";

    public bool TryCreateControl(MarkupNode node, [NotNullWhen(true)] out Control? control)
    {
        control = null;
        if (!node.Attributes.TryGetValue(PaperFields.OffsetAttribute, out var index) ||
            !index.TryGetLong(out var offset))
            return false;

        control = new PaperFieldControl((int) offset);
        return true;
    }
}

// Keep the same footprint during editing. Only allocate an editor for a clicked field.
internal sealed class PaperFieldControl : BoxContainer
{
    public readonly int Offset;
    public event Action<string>? Submitted;
    public readonly record struct Draft(string Text, int Cursor, int Selection, bool Focused);

    public Draft? GetDraft() => _input == null || string.IsNullOrWhiteSpace(_input.Text)
        ? null
        : new Draft(_input.Text, _input.CursorPosition, _input.SelectionStart, _input.HasKeyboardFocus());

    public void RestoreDraft(Draft draft)
    {
        BeginEdit(draft.Focused);
        _input!.SetText(draft.Text, invokeEvent: true);
        _input.CursorPosition = draft.Cursor;
        _input.SelectionStart = draft.Selection;
    }

    private LineEdit? _input;
    private bool _hovered;

    public PaperFieldControl(int offset)
    {
        Offset = offset;
        SetSize = new Vector2(148, 19);
        SeparationOverride = 0;
        MouseFilter = MouseFilterMode.Stop;
        DefaultCursorShape = CursorShape.IBeam;
        ToolTip = Loc.GetString("dl-paper-field-hint");
        OnMouseEntered += _ => _hovered = true;
        OnMouseExited += _ => _hovered = false;
        OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.UIClick || Submitted == null)
                return;

            BeginEdit();
            args.Handle();
        };
    }

    public void Lock()
    {
        DefaultCursorShape = CursorShape.Arrow;
        ToolTip = Loc.GetString("paper-tamper-proof-modified-message");
    }

    private void BeginEdit(bool focus = true)
    {
        if (_input != null)
        {
            _input.GrabKeyboardFocus();
            return;
        }

        var editor = new LineEdit
        {
            HorizontalExpand = true,
            StyleBoxOverride = new StyleBoxFlat { BackgroundColor = Color.FromHex("#223B50") },
            IsValid = PaperFields.IsValidInput,
            ToolTip = Loc.GetString("dl-paper-field-hint"),
        };
        var confirm = new ConfirmButton { Disabled = true, ToolTip = Loc.GetString("dl-paper-field-save") };
        _input = editor;
        AddChild(editor);
        AddChild(confirm);
        editor.OnTextChanged += _ => confirm.Disabled = string.IsNullOrWhiteSpace(editor.Text);
        editor.OnTextEntered += _ => Submit();
        confirm.OnPressed += _ => Submit();
        editor.OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.TextReleaseFocus)
                return;

            args.Handle();
            editor.ReleaseKeyboardFocus();
            _input = null;
            RemoveAllChildren();
        };
        if (focus)
            editor.GrabKeyboardFocus();
    }

    private void Submit()
    {
        if (_input == null || string.IsNullOrWhiteSpace(_input.Text))
            return;

        Submitted?.Invoke(_input.Text);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (_input != null)
            return;

        var active = _hovered && Submitted != null;
        if (active)
            handle.DrawRect(PixelSizeBox, new Color(40, 116, 188, 40));

        handle.DrawLine(new Vector2(1, PixelHeight - 2), new Vector2(PixelWidth - 1, PixelHeight - 2),
            active ? Color.FromHex("#1765A1") : Color.FromHex("#526072"));
    }

    private sealed class ConfirmButton : BaseButton
    {
        public ConfirmButton()
        {
            SetWidth = 22;
            DefaultCursorShape = CursorShape.Hand;
        }

        protected override void Draw(DrawingHandleScreen handle)
        {
            handle.DrawRect(PixelSizeBox, Disabled ? Color.FromHex("#53606B") : Color.FromHex("#236846"));
            var center = new Vector2(PixelWidth, PixelHeight) / 2;
            var corner = center + new Vector2(-2, 4) * UIScale;
            handle.DrawLine(center - new Vector2(6, 0) * UIScale, corner, Color.White);
            handle.DrawLine(corner, center + new Vector2(6, -4) * UIScale, Color.White);
        }
    }
}
