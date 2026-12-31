using System;
using System.Text;

namespace Content.Client.Botany.UI;

/// <summary>Search only player-facing terms, never prototype IDs.</summary>
public static class SelectorGenomeSearch
{
    public static bool IsBlank(string query) => string.IsNullOrWhiteSpace(query);

    public static bool Matches(string query, string title, string description, string aliases = "")
    {
        var normalized = Normalize(query);
        return normalized.Length == 0 || Normalize(title).Contains(normalized, StringComparison.Ordinal) ||
            Normalize(description).Contains(normalized, StringComparison.Ordinal) ||
            Normalize(aliases).Contains(normalized, StringComparison.Ordinal);
    }

    private static string Normalize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || c == '|')
                continue;
            var lower = char.ToLowerInvariant(c);
            result.Append(lower switch { 'ё' => 'е', '−' => '-', _ => lower });
        }
        return result.ToString();
    }
}
