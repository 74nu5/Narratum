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
    /// The text without a first paragraph that only repeats the author's hidden directive. Seen on
    /// the live bench of 30/11/2026, twice on the jump page: « Le lendemain à 9 h, au cabinet : Claire
    /// entre dans le bureau… », in the third person, opened a page told in the first.
    /// </summary>
    public static string StripDirectiveEcho(string text, string? directive)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(directive))
            return text;

        var normalized = text.Replace("\r\n", "\n").TrimStart();
        var end = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        if (end < 0)
            return text;

        static string Key(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '«', '»', '"', '.').ToLowerInvariant();
        return Key(normalized[..end]) == Key(directive) ? normalized[(end + 2)..].TrimStart('\n') : text;
    }

    /// <summary>
    /// The text without the lines that state a counter the code keeps (« **Soupçons : 2** »), the
    /// secret notes the narrator sometimes wrote after it included (« Soupçons : 0 — en secret : … »,
    /// live bench of 30/11/2026). The code shows the counter under the page.
    /// </summary>
    public static string StripCounterLines(string text, IEnumerable<string>? counters)
    {
        var names = (counters ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (string.IsNullOrEmpty(text) || names.Count == 0)
            return text;

        var kept = text.Replace("\r\n", "\n").Split('\n')
            .Where(line => !names.Any(name => System.Text.RegularExpressions.Regex.IsMatch(
                line,
                @"^[\s*_«»""]*" + System.Text.RegularExpressions.Regex.Escape(name.Trim()) + @"\s*:\s*\d+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)));
        return string.Join('\n', kept).TrimEnd();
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

    /// <summary>
    /// The end of a page on one line, at most about <paramref name="maxChars"/> characters, starting
    /// at a sentence when the page is longer: what a page written with no choice picks up from.
    /// </summary>
    public static string Ending(string text, int maxChars)
    {
        var flat = string.Join(' ', text.Split(['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= maxChars)
            return flat;

        var tail = flat[^maxChars..];
        for (var i = 0; i < tail.Length - 1; i++)
        {
            if (tail[i] is not ('.' or '!' or '?' or '…') || tail[i + 1] != ' ')
                continue;

            // A closing quote right after the sentence's end belongs to it.
            var next = i + 2;
            if (next < tail.Length && tail[next] == '»')
                next += 2;
            if (next < tail.Length)
                return tail[next..];
        }

        return "…" + tail.TrimStart();
    }
}
