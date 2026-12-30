namespace Content.Shared.Administration;

public static class UnbanReason
{
    public const int MaxLength = 2000;

    // Count Unicode characters consistently with the bot, including supplementary-plane emoji.
    public static bool IsValid(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return false;

        var text = reason.Trim();
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (++count > MaxLength || text[i] == '\0' || char.IsLowSurrogate(text[i]))
                return false;
            if (char.IsHighSurrogate(text[i]) && (++i == text.Length || !char.IsLowSurrogate(text[i])))
                return false;
        }
        return true;
    }
}
