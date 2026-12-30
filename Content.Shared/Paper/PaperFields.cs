using System.Text;
using Robust.Shared.Utility;

namespace Content.Shared.Paper;

public static class PaperFields
{
    public const string Marker = "[field]";
    public const string Checkbox = "[checkbox]";
    public const string Checked = "[checked]";
    public const int MaxLength = 128;

    // Not a legal markup attribute. Only fields matched to the source can supply a control.
    public const string OffsetAttribute = "$offset";

    public static bool IsValidInput(string value)
    {
        var length = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (++length > MaxLength || Rune.IsControl(rune) || rune.Value is 0x2028 or 0x2029)
                return false;
        }

        return true;
    }

    // Keep source offsets rather than re-serializing the whole document, which would
    // change the spelling of unrelated markup and the sheet's character count.
    public static FormattedMessage Format(string content) => Format(content, out _);

    private static FormattedMessage Format(string content, out string? error)
    {
        var message = FormattedMessage.FromMarkupPermissive(content, out error);
        BindOffsets(message, content, "field", Marker);
        BindOffsets(message, content, "checkbox", Checkbox);
        BindOffsets(message, content, "checked", Checked);
        return message;
    }

    private static void BindOffsets(FormattedMessage message, string content, string name, string marker)
    {
        if (!content.Contains(marker, StringComparison.Ordinal))
            return;

        var offset = 0;
        foreach (var node in message)
        {
            if (node.Name != name || node.Closing || node.Attributes.Count != 0 || node.Value != default)
                continue;

            offset = NextMarker(content, offset, marker);
            if (offset < 0)
                break;

            node.Attributes[OffsetAttribute] = new MarkupParameter(offset);
            offset += marker.Length;
        }

        // A marker inside a quoted parameter is not a field. Never guess which
        // occurrence to replace if the parser and the raw sheet disagree.
        if (offset >= 0 && NextMarker(content, offset, marker) < 0)
            return;

        foreach (var node in message)
        {
            if (node.Name == name)
                node.Attributes.Remove(OffsetAttribute);
        }
    }

    private static int NextMarker(string content, int start, string marker)
    {
        while (true)
        {
            var offset = content.IndexOf(marker, start, StringComparison.Ordinal);
            if (offset < 0)
                return -1;

            var before = offset;
            while (before > 0 && content[before - 1] == '\\')
                before--;
            if ((offset - before) % 2 == 0)
                return offset;
            start = offset + marker.Length;
        }
    }

    public static bool TrySetCheckbox(string content, int offset, bool check, out string result)
    {
        result = content;
        var marker = check ? Checkbox : Checked;
        if (offset < 0 || offset > content.Length - marker.Length ||
            !content.AsSpan(offset, marker.Length).SequenceEqual(marker))
            return false;

        var name = check ? "checkbox" : "checked";
        foreach (var node in Format(content))
        {
            if (node.Name != name || !node.Attributes.TryGetValue(OffsetAttribute, out var index) || index.LongValue != offset)
                continue;

            result = content[..offset] + (check ? Checked : Checkbox) + content[(offset + marker.Length)..];
            return true;
        }

        return false;
    }

    public static bool TryFill(string content, int offset, string value, out string result)
    {
        result = content;
        if (offset < 0 || offset > content.Length - Marker.Length ||
            string.IsNullOrWhiteSpace(value) || !IsValidInput(value) ||
            !content.AsSpan(offset, Marker.Length).SequenceEqual(Marker))
            return false;

        var message = Format(content, out var error);
        foreach (var node in message)
        {
            if (node.Name != "field" || !node.Attributes.TryGetValue(OffsetAttribute, out var index) || index.LongValue != offset)
                continue;

            var answer = value.Trim();
            var filled = content[..offset] + FormattedMessage.EscapeText(answer) + content[(offset + Marker.Length)..];

            // The permissive parser can display unmatched brackets as plain text.
            // Do not let a value complete a new tag across such a boundary, e.g.
            // "[[field]]" + "bold" turning into "[bold]" on a stamped sheet.
            if (error != null || content.Contains('"'))
            {
                var expected = new StringBuilder();
                foreach (var part in message)
                {
                    if (part == node)
                        expected.Append(answer);
                    else if (part.IsPlainText)
                        expected.Append(part.Value.StringValue);
                }

                if (FormattedMessage.RemoveMarkupPermissive(filled) != expected.ToString())
                    return false;
            }

            result = filled;
            return true;
        }

        return false;
    }
}
