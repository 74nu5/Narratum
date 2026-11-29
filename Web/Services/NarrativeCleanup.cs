namespace Narratum.Web.Services;

/// <summary>
/// Tidies the narrator's prose before it is saved. Seen live on 29/11/2026: Cydonia sometimes
/// opens a page with a Markdown title (« # Le Pont des Verriers — Page 2 ») that belongs to no
/// story — the page already has its title and number.
/// </summary>
public static class NarrativeCleanup
{
    /// <summary>The text without the Markdown headings (and blank lines) it starts with.</summary>
    public static string StripLeadingHeadings(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var first = 0;
        while (first < lines.Length
               && (string.IsNullOrWhiteSpace(lines[first]) || lines[first].TrimStart().StartsWith('#')))
        {
            first++;
        }

        // Nothing but headings: keep the text rather than save an empty page.
        return first == 0 || first == lines.Length ? text : string.Join("\n", lines[first..]);
    }

    /// <summary>
    /// The text up to its last complete sentence, or null when it has none: what is left of a page
    /// cut by the token limit.
    /// </summary>
    public static string? TrimToLastSentence(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var trimmed = text.TrimEnd();
        var end = trimmed.LastIndexOfAny(['.', '!', '?', '…']);
        if (end < 0)
            return null;

        // Keep a closing quote or guillemet that ends the sentence, French spacing included (« moi. »).
        var closing = System.Text.RegularExpressions.Regex.Match(trimmed[(end + 1)..], @"^[\s  ]*[»""”)]+");
        return trimmed[..(end + 1)] + (closing.Success ? closing.Value : string.Empty);
    }
}
