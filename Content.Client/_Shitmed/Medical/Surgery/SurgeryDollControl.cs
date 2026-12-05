// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Content.Shared._Shitmed.Targeting;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._Shitmed.Medical.Surgery;

public sealed class SurgeryDollControl : Control
{
    public readonly record struct Part(Texture? Texture, Color Fallback, bool Bleeding, bool Selected, string Name, Action Select);

    private const float Scale = 7f;
    private static readonly (TargetBodyPart Slot, int X, int Y, int W, int H)[] Regions =
    {
        (TargetBodyPart.Torso, 11, 10, 9, 7),
        (TargetBodyPart.Groin, 11, 17, 9, 5),
        (TargetBodyPart.Head, 12, 3, 7, 7),
        (TargetBodyPart.RightLeg, 11, 20, 4, 6),
        (TargetBodyPart.LeftLeg, 16, 20, 4, 6),
        (TargetBodyPart.RightFoot, 9, 26, 6, 3),
        (TargetBodyPart.LeftFoot, 16, 26, 6, 3),
        (TargetBodyPart.RightArm, 7, 10, 5, 6),
        (TargetBodyPart.LeftArm, 19, 10, 5, 6),
        (TargetBodyPart.RightHand, 7, 16, 4, 4),
        (TargetBodyPart.LeftHand, 20, 16, 4, 4),
    };

    private readonly Dictionary<TargetBodyPart, Control> _hitAreas = new();
    private IReadOnlyDictionary<TargetBodyPart, Part> _parts = new Dictionary<TargetBodyPart, Part>();
    private TargetBodyPart? _hovered;

    public SurgeryDollControl()
    {
        SetSize = new Vector2(32 * Scale);
        foreach (var (slot, x, y, w, h) in Regions)
        {
            var hit = new Control
            {
                MouseFilter = MouseFilterMode.Stop,
                DefaultCursorShape = CursorShape.Hand,
                HorizontalAlignment = HAlignment.Left,
                VerticalAlignment = VAlignment.Top,
                Margin = new Thickness(x * Scale, y * Scale, 0, 0),
                SetSize = new Vector2(w * Scale, h * Scale),
                Visible = false,
            };
            hit.OnMouseEntered += _ => _hovered = slot;
            hit.OnMouseExited += _ => { if (_hovered == slot) _hovered = null; };
            hit.OnKeyBindDown += args =>
            {
                if (args.Function != EngineKeyFunctions.UIClick || !_parts.TryGetValue(slot, out var part))
                    return;
                part.Select();
                args.Handle();
            };
            _hitAreas.Add(slot, hit);
            AddChild(hit);
        }
    }

    public void SetParts(IReadOnlyDictionary<TargetBodyPart, Part> parts)
    {
        _parts = parts;
        foreach (var (slot, hit) in _hitAreas)
        {
            hit.Visible = parts.TryGetValue(slot, out var data);
            hit.ToolTip = hit.Visible ? data.Name : null;
        }
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        var scale = Scale * UIScale;
        var canvas = UIBox2.FromDimensions(Vector2.Zero, new Vector2(32 * scale));
        foreach (var (slot, x, y, w, h) in Regions)
        {
            if (!_parts.TryGetValue(slot, out var part))
                continue;
            var region = UIBox2.FromDimensions(new Vector2(x, y) * scale, new Vector2(w, h) * scale);
            if (part.Texture is { } texture)
                handle.DrawTextureRect(texture, canvas, Color.White);
            else
                handle.DrawRect(region, part.Fallback);
        }
        foreach (var (slot, x, y, w, h) in Regions)
        {
            if (!_parts.TryGetValue(slot, out var part))
                continue;
            var origin = new Vector2(x, y) * scale;
            var size = new Vector2(w, h) * scale;
            if (part.Selected || _hovered == slot)
            {
                var line = MathF.Max(1f, UIScale);
                var color = part.Selected ? Color.FromHex("#8ecfff") : Color.White;
                handle.DrawRect(UIBox2.FromDimensions(origin, new Vector2(size.X, line)), color);
                handle.DrawRect(UIBox2.FromDimensions(origin + new Vector2(0, size.Y - line), new Vector2(size.X, line)), color);
                handle.DrawRect(UIBox2.FromDimensions(origin, new Vector2(line, size.Y)), color);
                handle.DrawRect(UIBox2.FromDimensions(origin + new Vector2(size.X - line, 0), new Vector2(line, size.Y)), color);
            }
            if (part.Bleeding)
                handle.DrawRect(UIBox2.FromDimensions(origin + new Vector2(size.X - 1.5f * scale, 0), new Vector2(1.5f * scale)), Color.FromHex("#f05050"));
        }
    }
}
