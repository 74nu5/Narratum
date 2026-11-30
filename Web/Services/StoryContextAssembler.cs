using System.Globalization;
using System.Text;
using System.Text.Json;
using Narratum.Core;
using Narratum.Orchestration.Models;
using Narratum.Web.Services.Prompting;

namespace Narratum.Web.Services;

/// <summary>What the assembler gave the narrator, and what it weighs against the budget.</summary>
/// <param name="Section">The story context to put in the prompt.</param>
/// <param name="SummaryText">The summaries alone (global, then the open chapter), or null.</param>
/// <param name="EstimatedTokens">The whole prompt's estimated weight.</param>
/// <param name="Budget">The most the prompt may weigh.</param>
/// <param name="FullPages">Pages given in full.</param>
/// <param name="SummaryLines">Page summaries of the open chapter given.</param>
/// <param name="DroppedLines">Page summaries left out for lack of room.</param>
/// <param name="LatestPageCut">The last page itself had to be shortened (last resort).</param>
public sealed record AssembledContext(
    string Section,
    string? SummaryText,
    int EstimatedTokens,
    int Budget,
    int FullPages,
    int SummaryLines,
    int DroppedLines,
    bool LatestPageCut)
{
    /// <summary>« 3 120 / 5 900 tokens (53 %) · 2 pages intégrales · 4 résumés de page ».</summary>
    public string Describe()
    {
        var french = CultureInfo.GetCultureInfo("fr-FR");
        var parts = new List<string>
        {
            $"{this.EstimatedTokens.ToString("N0", french)} / {this.Budget.ToString("N0", french)} tokens estimés "
                + $"({(this.Budget > 0 ? 100 * this.EstimatedTokens / this.Budget : 0)} %)",
            this.FullPages == 1 ? "1 page intégrale" : $"{this.FullPages} pages intégrales",
        };
        if (this.SummaryLines > 0)
            parts.Add(this.SummaryLines == 1 ? "1 résumé de page" : $"{this.SummaryLines} résumés de page");
        if (this.DroppedLines > 0)
            parts.Add($"{this.DroppedLines} résumé(s) écarté(s) faute de place");
        if (this.LatestPageCut)
            parts.Add("dernière page raccourcie");
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Builds the narrator's story context under a token budget (design 3.C): the global summary of the
/// closed chapters, the open chapter page by page, then the latest pages in full — as many as fit,
/// at most <see cref="MaxFullPages"/>, never fewer than one. When even that is too much, the oldest
/// page summaries go first, then the latest page is shortened from its start. The bible and the
/// global summary always stay.
/// </summary>
public static class StoryContextAssembler
{
    /// <summary>Pages given in full at most (the setting goes from 1 to this).</summary>
    public const int MaxFullPages = 3;

    /// <summary>Share of the free context kept in reserve (design 3.C: −15 %).</summary>
    public const double Margin = 0.15;

    /// <summary>
    /// The budget of a prompt: the context the model is loaded with, minus the room its answer
    /// needs, minus the margin.
    /// </summary>
    public static int Budget(int contextLength, int maxOutputTokens)
        => Math.Max(0, (int)((contextLength - maxOutputTokens) * (1 - Margin)));

    /// <summary>Assembles the context of the page that follows the memory's last page.</summary>
    /// <param name="memory">The story's memory.</param>
    /// <param name="budget">The most the whole prompt may weigh, in tokens.</param>
    /// <param name="fixedTokens">What the rest of the prompt weighs (instructions, bible, choice…).</param>
    /// <param name="estimate">The token estimate of a text.</param>
    /// <param name="maxFullPages">Recent pages to give in full at most, budget permitting.</param>
    /// <param name="afterGlobal">
    /// A section that changes only when a chapter closes (the hidden secrets of the closed
    /// chapters), placed right after the global summary.
    /// </param>
    /// <param name="withSecrets">
    /// Attach each open page's hidden secrets to its line, and the latest page's after it: the
    /// prompt then only grows by one line from a page to the next, which is all the server rereads.
    /// </param>
    public static AssembledContext Assemble(
        StoryMemoryView memory,
        int budget,
        int fixedTokens,
        Func<string, int> estimate,
        int maxFullPages = MaxFullPages,
        string? afterGlobal = null,
        bool withSecrets = false)
    {
        if (memory.Pages.Count == 0)
            return new AssembledContext(afterGlobal ?? string.Empty, null, fixedTokens, budget, 0, 0, 0, false);

        var nextPage = memory.Pages[^1].PageIndex + 1;
        var global = memory.GlobalBefore(nextPage);
        var open = memory.OpenPagesBefore(nextPage);
        var latest = memory.Pages[^1];

        var full = new List<PageDigest> { latest };
        int Weight(IReadOnlyList<PageDigest> pages, IReadOnlyList<PageDigest> lines)
            => fixedTokens + estimate(Render(global, afterGlobal, lines, pages, withSecrets));
        List<PageDigest> LinesFor(IReadOnlyList<PageDigest> pages)
            => [.. open.Where(p => !string.IsNullOrWhiteSpace(p.Summary) && pages.All(f => f.PageIndex != p.PageIndex))];

        // As many recent pages in full as the budget allows.
        for (var i = memory.Pages.Count - 2; i >= 0 && full.Count < Math.Clamp(maxFullPages, 1, MaxFullPages); i--)
        {
            var candidate = new List<PageDigest>(full);
            candidate.Insert(0, memory.Pages[i]);
            if (Weight(candidate, LinesFor(candidate)) > budget)
                break;
            full = candidate;
        }

        // Too heavy even so: the oldest page summaries go first.
        var lines = LinesFor(full);
        var dropped = 0;
        while (lines.Count > 0 && Weight(full, lines) > budget)
        {
            lines.RemoveAt(0);
            dropped++;
        }

        // Last resort: the latest page loses its beginning.
        var cut = false;
        var total = Weight(full, lines);
        if (total > budget && full.Count == 1)
        {
            var room = budget - (total - estimate(latest.Text));
            var keep = (int)Math.Max(0, room * (latest.Text.Length / (double)Math.Max(1, estimate(latest.Text))));
            if (keep < latest.Text.Length)
            {
                full = [latest with { Text = "…" + latest.Text[^Math.Max(1, keep)..] }];
                cut = true;
                total = Weight(full, lines);
            }
        }

        return new AssembledContext(
            Render(global, afterGlobal, lines, full, withSecrets), RenderSummaries(global, lines), total, budget, full.Count, lines.Count, dropped, cut);
    }

    /// <summary>The summaries as a prompt section: the global one, then the open chapter page by page.</summary>
    public static string? RenderSummaries(string? global, IReadOnlyList<PageDigest> lines)
        => RenderSummaries(global, lines, withSecrets: false);

    /// <summary>The hidden secrets a page planted (those only the narrator knows).</summary>
    public static IReadOnlyList<string> HiddenSecretsOf(PageDigest page)
    {
        if (string.IsNullOrWhiteSpace(page.SecretsJson))
            return [];

        try
        {
            return [.. (JsonSerializer.Deserialize<List<StorySecret>>(page.SecretsJson) ?? [])
                .Where(s => !s.IsRevealed && !string.IsNullOrWhiteSpace(s.Content))
                .Select(s => s.Content.Trim())];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // The wordings are in Prompts/commun/resumes.prompty and Prompts/narrateur/memoire.prompty.
    private static string? RenderSummaries(string? global, IReadOnlyList<PageDigest> lines, bool withSecrets)
    {
        var text = PromptTemplates.Text("commun/resumes", new()
        {
            ["global"] = PromptTemplates.Trimmed(global),
            ["lignes"] = PromptTemplates.List(lines, l => new Dictionary<string, object?>
            {
                ["index"] = l.PageIndex,
                ["resume"] = l.Summary!.Trim(),
                ["secrets"] = PromptTemplates.List(withSecrets ? HiddenSecretsOf(l) : [], s => s),
            }),
            ["avecSecrets"] = withSecrets,
        });
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The story context, from what changes least to what changes most: global summary, the rare
    /// section, the open chapter page by page, then the pages in full. The pages' hidden notes follow
    /// them in the very form the narrator writes them (lot 9): seen live on 29/11/2026, the narrator
    /// copied the earlier « (En secret, …) » form into its page.
    /// </summary>
    private static string Render(
        string? global, string? afterGlobal, IReadOnlyList<PageDigest> lines, IReadOnlyList<PageDigest> fullPages, bool withSecrets)
        => PromptTemplates.Text("narrateur/memoire", new()
        {
            ["resumeGlobal"] = RenderSummaries(global, []) ?? string.Empty,
            ["apresGlobal"] = PromptTemplates.Trimmed(afterGlobal),
            ["chapitre"] = RenderSummaries(null, lines, withSecrets) ?? string.Empty,
            ["pages"] = PromptTemplates.List(fullPages, p => new Dictionary<string, object?>
            {
                ["index"] = p.PageIndex,
                ["texte"] = p.Text.Trim(),
                ["notes"] = PromptTemplates.List(withSecrets ? HiddenSecretsOf(p) : [], s => s),
            }),
            ["avecSecrets"] = withSecrets,
            ["separateur"] = NarratorNotes.Separator,
        });
}
