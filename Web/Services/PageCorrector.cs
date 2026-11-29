using System.Text.RegularExpressions;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// Applies the consistency agent's corrections to a page (lot 10; decision Q15): sentence by
/// sentence, only where the sentence is found once in the page and the correction stays a
/// correction (a few words changed, not a rewrite). The model proposes, the code decides.
/// </summary>
public static class PageCorrector
{
    /// <summary>The most sentences corrected in one page.</summary>
    public const int MaxCorrections = 3;

    /// <summary>A correction keeps at least this share of the sentence's words: a fix, not a rewrite.</summary>
    public const double MinKeptWords = 0.5;

    /// <summary>
    /// The page with the accepted corrections, what was corrected, and what was rejected and why.
    /// </summary>
    public static CorrectionOutcome Apply(string text, IReadOnlyList<Inconsistency>? issues, string? authorDirective = null)
    {
        var applied = new List<PageCorrection>();
        var rejected = new List<string>();
        var asked = DirectiveWords(authorDirective);

        foreach (var issue in issues ?? [])
        {
            var sentence = issue.Sentence?.Trim() ?? string.Empty;
            var correction = issue.Correction?.Trim() ?? string.Empty;
            var reason = issue.Contradicts?.Trim() ?? string.Empty;
            if (sentence.Length == 0)
                continue;

            if (applied.Count == MaxCorrections)
            {
                rejected.Add($"« {Short(sentence)} » : plus de {MaxCorrections} corrections pour une page");
                continue;
            }

            if (Why(sentence, correction) is { } refusal)
            {
                rejected.Add($"« {Short(sentence)} » : {refusal}");
                continue;
            }

            // Seen live on 29/11/2026: told the author asked for a red silk dress, the agent still
            // put the grey sweater back, and the page then spoke of both.
            if (Words(sentence).Intersect(asked).Except(Words(correction)).FirstOrDefault() is { } removed)
            {
                rejected.Add($"« {Short(sentence)} » : la correction retire ce que la consigne de l'auteur demande (« {removed.ToLowerInvariant()} »)");
                continue;
            }

            if (Locate(text, sentence) is not { } span)
            {
                rejected.Add($"« {Short(sentence)} » : phrase introuvable dans la page, ou trouvée plusieurs fois");
                continue;
            }

            var original = text.Substring(span.Start, span.Length);
            text = text[..span.Start] + correction + text[(span.Start + span.Length)..];
            applied.Add(new PageCorrection(original, correction, reason));
        }

        return new CorrectionOutcome(text, applied, rejected);
    }

    /// <summary>
    /// The page with a correction undone (the narrator's sentence put back), or null when the
    /// corrected sentence is no longer in the page (edited since).
    /// </summary>
    public static string? Undo(string text, PageCorrection correction)
    {
        var at = text.IndexOf(correction.Corrected, StringComparison.Ordinal);
        return at < 0 ? null : text[..at] + correction.Original + text[(at + correction.Corrected.Length)..];
    }

    // Why a correction is refused, or null when it is a correction.
    private static string? Why(string sentence, string correction)
    {
        if (correction.Length == 0)
            return "pas de correction proposée";
        if (Key(correction) == Key(sentence))
            return "la correction ne change rien";
        // Seen live on 29/11/2026: « Je suis pieds nus… » became « Je suis pieds nus…, mes gants aux
        // mains » — the faulty detail stays, a detail is added: no fix.
        if (Key(correction).StartsWith(Key(sentence).TrimEnd('.', '!', '?', '…', ' '), StringComparison.Ordinal))
            return "la correction ajoute à la phrase sans rien y corriger";
        if (correction.Contains('\n'))
            return "la correction déborde sur plusieurs paragraphes";
        if (correction.Length > sentence.Length * 2 + 20 || correction.Length * 5 < sentence.Length * 2)
            return "la correction réécrit la phrase au lieu de la corriger";

        var words = Words(sentence);
        if (words.Count > 0 && words.Count(Words(correction).Contains) < words.Count * MinKeptWords)
            return "la correction réécrit la phrase au lieu de la corriger";
        return null;
    }

    // Where the sentence is in the page: word for word, else the one sentence that matches it once
    // quotes, apostrophes, spaces and accents are set aside. Null when absent or ambiguous.
    private static (int Start, int Length)? Locate(string text, string sentence)
    {
        var at = text.IndexOf(sentence, StringComparison.Ordinal);
        if (at >= 0)
            return text.IndexOf(sentence, at + 1, StringComparison.Ordinal) < 0 ? (at, sentence.Length) : null;

        var key = Key(sentence);
        var matches = Sentences(text).Where(s => Key(text.Substring(s.Start, s.Length)) == key).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    // The sentences of the page, with their place: up to their end mark (and a closing quote), or
    // to the end of the line.
    private static IEnumerable<(int Start, int Length)> Sentences(string text)
        => Regex.Matches(text, @"[^\s][^.!?…\n]*(?:[.!?…]+[»”""]?|(?=\n)|$)")
            .Select(m => (m.Index, m.Length));

    // A sentence without what a copy may change: case, accents, quotes, apostrophes, spaces.
    private static string Key(string text)
    {
        var folded = NarratorNotes.Fold(text)
            .Replace('’', '\'').Replace('‘', '\'')
            .Replace('«', '"').Replace('»', '"').Replace('“', '"').Replace('”', '"');
        return Regex.Replace(Regex.Replace(folded, @"\s+", " "), @" (?=[.,;:!?…""])", string.Empty).Trim(' ', '"');
    }

    /// <summary>Common words of a directive that say nothing of what it asks.</summary>
    private static readonly HashSet<string> DirectiveStopWords =
        ["DANS", "CETTE", "PAGE", "DECRIS", "DECRIRE", "SANS", "JAMAIS", "AVEC", "POUR", "PLUS", "ELLE", "MAIS",
         "COMME", "TOUT", "TOUS", "SONT", "ETRE", "FAIT", "TRES", "QUAND", "PUIS", "AUSSI", "EXPLIQUER", "CHANGEMENT"];

    // The words a correction must keep: those of the author's directive, without the common ones.
    private static HashSet<string> DirectiveWords(string? directive)
        => string.IsNullOrWhiteSpace(directive) ? [] : [.. Words(directive).Where(w => !DirectiveStopWords.Contains(w))];

    private static HashSet<string> Words(string text)
        => Regex.Split(NarratorNotes.Fold(text), @"[^\p{L}]+").Where(w => w.Length >= 4).ToHashSet(StringComparer.Ordinal);

    private static string Short(string text) => text.Length <= 60 ? text : text[..57] + "…";
}

/// <summary>The page after the consistency agent: corrected text, corrections, refusals.</summary>
public sealed record CorrectionOutcome(string Text, IReadOnlyList<PageCorrection> Applied, IReadOnlyList<string> Rejected);
