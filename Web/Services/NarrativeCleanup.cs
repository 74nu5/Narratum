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
}
