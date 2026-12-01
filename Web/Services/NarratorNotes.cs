using System.Globalization;
using System.Text;
using Narratum.Orchestration.Models;

namespace Narratum.Web.Services;

/// <summary>
/// The narrator's own hidden notes (lot 9; decision Q14): after its page, a separator line, then
/// one to three notes on what it prepares. It knows what it plans where the Secrets agent only
/// guesses, and the agent's call is saved. The stream shown to the player stops at the separator;
/// when the format is missed, the Secrets agent takes over.
/// </summary>
public static class NarratorNotes
{
    /// <summary>The separator line the narrator writes after its page.</summary>
    public const string Separator = "=== NOTES CACHÉES ===";

    /// <summary>The most notes kept from one page (P3: 28 notes in 10 pages pushed every page to escalate).</summary>
    public const int MaxNotes = 2;

    /// <summary>Beyond this, what follows the separator is no longer read (a looping narrator).</summary>
    public const int MaxNotesLength = 1500;

    /// <summary>A note the reader has just learned starts with this word; any other is hidden.</summary>
    public const string RevealedPrefix = "révélé";

    // The separator's words, without accents, case or decoration: « notes cachées », « NOTES CACHEES ».
    private const string Key = "NOTES CACHEES";

    // The forms the narrator writes it in: seen on the live bench of 01/12/2026, « === NOTES CACHÉS === »
    // on two pages, missed, and the notes stayed on the page for the reader.
    private static readonly string[] Keys = [Key, "NOTES CACHES", "NOTES CACHEE", "NOTE CACHEE", "NOTE CACHEES", "NOTE CACHES"];

    // The older form the narrator may still copy: « (En secret, à ne pas révéler : a ; b) ». Only
    // with its parenthesis, at the start of a line: prose may well open on « En secret, … ».
    private const string OldKey = "(EN SECRET";

    /// <summary>The instruction given to the narrator, in its system prompt (stable, cached).</summary>
    public static string Instruction => Narratum.Web.Services.Prompting.PromptTemplates.Text("narrateur/notes-consigne", new()
    {
        ["separateur"] = Separator,
        ["max"] = MaxNotes,
        ["prefixe"] = RevealedPrefix,
    });

    /// <summary>The last words of the narrator's message: the order it follows best.</summary>
    public static string Reminder => Narratum.Web.Services.Prompting.PromptTemplates.Text("narrateur/notes-rappel", new()
    {
        ["separateur"] = Separator,
        ["max"] = MaxNotes,
    });

    /// <summary>
    /// The notes written after the separator, as secrets: hidden unless they start with
    /// « révélé », at most <see cref="MaxNotes"/>.
    /// </summary>
    public static IReadOnlyList<StorySecret> Parse(string? notes)
    {
        var secrets = new List<StorySecret>();
        // One note per line; « ; » only splits the older one-line form « (En secret, … : a ; b) ».
        // Seen live on 29/11/2026: a note « … scellée depuis cent ans ; la carte d'hier l'a fait
        // réapparaître » became two.
        var lines = (notes ?? string.Empty).Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 1)
            lines = [.. lines[0].Split(';')];
        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('-', '•', '*', '–', '—', ',', ' ').Trim().TrimEnd(')').Trim();
            if (Fold(line).StartsWith("A NE PAS REVELER", StringComparison.Ordinal) && line.IndexOf(':') is var colon and >= 0)
                line = line[(colon + 1)..].Trim();
            line = StripNumber(line);
            if (line.Length < 8 || IsSeparator(line))
                continue;

            var revealed = Fold(line).StartsWith("REVELE", StringComparison.Ordinal);
            if (revealed)
                line = line[RevealedPrefix.Length..].TrimStart('e', 'E', 's', 'S', ' ', ':', '-', '—', '–').Trim();
            if (line.Length < 8)
                continue;

            secrets.Add(new StorySecret(line, "plot", revealed));
            if (secrets.Count == MaxNotes)
                break;
        }

        return StorySecrets.Clean(secrets);
    }

    /// <summary>
    /// The page and its notes when the separator was written inside a line, where the stream could
    /// not catch it: (page, notes), or null when there is no separator.
    /// </summary>
    public static (string Page, string Notes)? SplitInline(string text)
    {
        // Folding keeps the length of precomposed text, so its positions are the text's.
        var folded = Fold(text);
        var old = folded.IndexOf(OldKey, StringComparison.Ordinal);
        if (old >= 0 && (old == 0 || text[old - 1] == '\n'))
            return (text[..old].TrimEnd(), text[(old + OldKey.Length)..]);

        foreach (var at in Keys.SelectMany(k => Occurrences(folded, k)).Distinct().Order())
        {
            // Back over the decoration before the words (« === », « ** »): two marks at least, so
            // that prose (« ses notes cachées ») never cuts the page.
            var start = at;
            var marks = 0;
            while (start > 0 && "=-#*_[(«: \t".Contains(text[start - 1]))
            {
                if ("=-#*_[".Contains(text[start - 1]))
                    marks++;
                start--;
            }

            if (marks < 2)
                continue;

            var end = text.IndexOf('\n', at);
            return (text[..start].TrimEnd(), end < 0 ? string.Empty : text[(end + 1)..]);
        }

        return null;
    }

    /// <summary>True when a whole line is the separator, however decorated.</summary>
    public static bool IsSeparator(string line)
    {
        var bare = Bare(line);
        return Keys.Any(k => bare.StartsWith(k, StringComparison.Ordinal)
                             && (bare.Length == k.Length || !char.IsLetter(bare[k.Length])))
               || Fold(line.TrimStart()).StartsWith(OldKey, StringComparison.Ordinal);
    }

    /// <summary>The line so far is decoration only, or the start of a separator.</summary>
    internal static bool MayBecomeSeparator(string line)
    {
        var bare = Bare(line);
        var opening = Fold(line.TrimStart());
        return bare.Length == 0
               || Keys.Any(k => k.StartsWith(bare, StringComparison.Ordinal))
               || (opening.Length > 0 && OldKey.StartsWith(opening, StringComparison.Ordinal));
    }

    private static IEnumerable<int> Occurrences(string text, string key)
    {
        for (var at = text.IndexOf(key, StringComparison.Ordinal); at >= 0; at = text.IndexOf(key, at + 1, StringComparison.Ordinal))
            yield return at;
    }

    // « 1. » or « 2) » before a note.
    private static string StripNumber(string line)
    {
        var i = 0;
        while (i < line.Length && char.IsDigit(line[i]))
            i++;
        return i > 0 && i < line.Length && (line[i] == '.' || line[i] == ')') ? line[(i + 1)..].Trim() : line;
    }

    // The line without its decoration (=, -, #, *, _, brackets, spaces at the ends), folded.
    internal static string Bare(string line)
        => Fold(line.Trim().Trim('=', '-', '#', '*', '_', '[', ']', '(', ')', '«', '»', ':', ' ', '\t'));

    internal static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToUpperInvariant(c));
        }

        return sb.ToString();
    }
}

/// <summary>
/// Splits the narrator's stream at the separator: the page goes on to the player as it comes,
/// the notes are kept aside. A line that may still turn into the separator is held back until it
/// does, or no longer can (a held line is a few characters: « === », « NOTES », « N »).
/// </summary>
public sealed class NotesSplitter
{
    private readonly StringBuilder _page = new();
    private readonly StringBuilder _notes = new();
    private readonly StringBuilder _held = new();
    private bool _lineStart = true;

    /// <summary>True once the separator was written.</summary>
    public bool Found { get; private set; }

    /// <summary>The page, without the separator and the notes.</summary>
    public string Page => _page.ToString();

    /// <summary>What followed the separator.</summary>
    public string Notes => _notes.ToString();

    /// <summary>True when the notes ran past their limit: nothing more is worth reading.</summary>
    public bool NotesFull => _notes.Length >= NarratorNotes.MaxNotesLength;

    /// <summary>Takes a chunk of the stream; returns what can be shown now.</summary>
    public string Append(string chunk)
    {
        if (Found)
        {
            _notes.Append(chunk);
            return string.Empty;
        }

        var shown = new StringBuilder();
        foreach (var c in chunk)
        {
            if (Found)
            {
                _notes.Append(c);
                continue;
            }

            // Inside a line already shown: the separator only ever opens a line.
            if (!_lineStart)
            {
                _page.Append(c);
                shown.Append(c);
                _lineStart = c == '\n';
                continue;
            }

            _held.Append(c);
            var line = _held.ToString();
            if (c == '\n')
            {
                // A whole line: the separator, or a line to release (« *** », « --- » scene breaks).
                if (NarratorNotes.IsSeparator(line))
                {
                    Found = true;
                    _held.Clear();
                }
                else
                {
                    Release(shown);
                }

                continue;
            }

            if (NarratorNotes.IsSeparator(line))
            {
                // The rest of the separator line (« === ») is dropped with it.
                Found = true;
                _held.Clear();
                continue;
            }

            if (!NarratorNotes.MayBecomeSeparator(line))
            {
                Release(shown);
                _lineStart = false;
            }
        }

        return shown.ToString();
    }

    /// <summary>The end of the stream: a line still held was not the separator.</summary>
    public string Flush()
    {
        if (Found || _held.Length == 0)
            return string.Empty;

        var shown = new StringBuilder();
        Release(shown);
        return shown.ToString();
    }

    private void Release(StringBuilder shown)
    {
        _page.Append(_held);
        shown.Append(_held);
        _held.Clear();
    }
}
