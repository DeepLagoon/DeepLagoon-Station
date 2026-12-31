using Content.Shared._DeepLagoon.Speech;

namespace Content.Client.Chat;

/// <summary>Keep the original RGB in history. Resolve it separately for each receiving surface.</summary>
public static class ChatNameMarkup
{
    private const string Open = "[ChatName=";
    private const string Close = "[/ChatName]";
    public static readonly Color DefaultBackground = Color.FromHex("#242424");

    private static int Start(string markup)
    {
        var index = markup.IndexOf(Open, StringComparison.Ordinal);
        // An escaped literal in speech is never a speaker marker.
        return index > 0 && markup[index - 1] == '\\' ? -1 : index;
    }

    public static bool HasColor(string markup) => Start(markup) >= 0;

    public static string Render(string markup, Color? background)
    {
        var start = Start(markup);
        if (start < 0)
            return markup;

        var rgb = start + Open.Length;
        var text = rgb + 8;
        if (text > markup.Length || markup[text - 1] != ']' ||
            !SpeechBarkSettings.IsNameColor(markup[rgb..(text - 1)]))
            return markup;
        var end = markup.IndexOf(Close, text, StringComparison.Ordinal);
        if (end < 0)
            return markup;

        var name = markup[text..end];
        if (background is { } bg)
        {
            var color = Readable(Color.FromHex(markup[rgb..(text - 1)]), bg);
            name = $"[color={color.ToHexNoAlpha()}]{name}[/color]";
        }

        return markup[..start] + name + markup[(end + Close.Length)..];
    }

    private static float Luminance(Color color)
    {
        static float Channel(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        return 0.2126f * Channel(color.R) + 0.7152f * Channel(color.G) + 0.0722f * Channel(color.B);
    }

    // Move just far enough towards white or black to reach 4.5:1 on the configured background.
    public static Color Readable(Color color, Color background)
    {
        var bg = Luminance(background);
        bool Clear(Color candidate)
        {
            var fg = Luminance(candidate);
            return MathF.Max(fg, bg) + 0.05f >= 4.5f * (MathF.Min(fg, bg) + 0.05f);
        }

        if (Clear(color))
            return color;

        var limit = bg < 0.179f ? Color.White : Color.Black;
        var low = 0f;
        var high = 1f;
        var best = limit;
        for (var i = 0; i < 10; i++)
        {
            var mid = (low + high) / 2;
            var step = Color.InterpolateBetween(color, limit, mid);
            var candidate = new Color(step.RByte, step.GByte, step.BByte);
            if (Clear(candidate))
            {
                high = mid;
                best = candidate;
            }
            else
                low = mid;
        }

        return best;
    }
}
