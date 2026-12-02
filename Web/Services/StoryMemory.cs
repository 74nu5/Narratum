using Narratum.Core;
using Narratum.Orchestration.Stages;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// How long chapters are (decision D8): the first one, which sets the story up, then the next ones.
/// Set from the Paramètres page.
/// </summary>
public sealed record ChapterSettings(int FirstChapterPages = ChapterSettings.DefaultFirst, int NextChapterPages = ChapterSettings.DefaultNext)
{
    public const int DefaultFirst = 8;
    public const int DefaultNext = 6;
    public const int MinPages = 2;
    public const int MaxPages = 50;

    /// <summary>The same settings, kept within sensible bounds.</summary>
    public ChapterSettings Clamped() => new(
        Math.Clamp(this.FirstChapterPages, MinPages, MaxPages),
        Math.Clamp(this.NextChapterPages, MinPages, MaxPages));
}

/// <summary>A chapter about to be closed: its number and its pages.</summary>
public sealed record ChapterSpan(int Number, int FirstPage, int LastPage);

/// <summary>
/// Where chapters fall. The first one runs from the opening (page 0) to page
/// <see cref="ChapterSettings.FirstChapterPages"/>; each next one follows the last chapter actually
/// closed, so changing the settings never moves a chapter already written.
/// </summary>
public static class ChapterPlan
{
    /// <summary>The chapter that follows the closed ones.</summary>
    public static ChapterSpan Next(IReadOnlyList<ClosedChapter> closed, ChapterSettings settings)
    {
        var s = settings.Clamped();
        if (closed.Count == 0)
            return new ChapterSpan(1, 0, s.FirstChapterPages);

        var last = closed[^1];
        return new ChapterSpan(last.Number + 1, last.LastPage + 1, last.LastPage + s.NextChapterPages);
    }

    /// <summary>The chapters whose last page is written but which are not closed yet, in order.</summary>
    public static IReadOnlyList<ChapterSpan> Pending(IReadOnlyList<ClosedChapter> closed, ChapterSettings settings, int lastWrittenPage)
    {
        var pending = new List<ChapterSpan>();
        var known = closed.ToList();
        var next = Next(known, settings);
        while (next.LastPage <= lastWrittenPage)
        {
            pending.Add(next);
            known.Add(new ClosedChapter(string.Empty, next.Number, next.FirstPage, next.LastPage, string.Empty, string.Empty));
            next = Next(known, settings);
        }

        return pending;
    }
}

/// <summary>
/// The story's memory at a given moment: its pages (with their summaries) and its closed chapters.
/// </summary>
public sealed record StoryMemoryView(IReadOnlyList<PageDigest> Pages, IReadOnlyList<ClosedChapter> Chapters)
{
    /// <summary>A memory with nothing but the page just before the one to write (stories without memory).</summary>
    public static StoryMemoryView LatestOnly(int pageIndex, string text) => new(pageIndex > 0 ? [new PageDigest(pageIndex, text, null)] : [], []);

    /// <summary>The global summary of the chapters closed before <paramref name="pageIndex"/>, or null.</summary>
    public string? GlobalBefore(int pageIndex)
        => this.Chapters.LastOrDefault(c => c.LastPage < pageIndex)?.GlobalSummary is { Length: > 0 } global ? global : null;

    /// <summary>The pages before <paramref name="pageIndex"/> that no closed chapter covers yet.</summary>
    public IReadOnlyList<PageDigest> OpenPagesBefore(int pageIndex)
    {
        var closedUpTo = this.Chapters.LastOrDefault(c => c.LastPage < pageIndex)?.LastPage ?? -1;
        return [.. this.Pages.Where(p => p.PageIndex > closedUpTo && p.PageIndex < pageIndex)];
    }

    /// <summary>
    /// What the story was before <paramref name="pageIndex"/>, as summaries: the global summary, then
    /// the open chapter page by page. Null when nothing is summarised yet.
    /// </summary>
    public string? SummaryTextBefore(int pageIndex)
        => StoryContextAssembler.RenderSummaries(
            this.GlobalBefore(pageIndex),
            [.. this.OpenPagesBefore(pageIndex).Where(p => !string.IsNullOrWhiteSpace(p.Summary))]);
}

/// <summary>Runs one analysis agent and returns its trace (GenerationService does the calling).</summary>
public delegate Task<AgentTraceInfo> AgentRunner(AgentType agent, string displayName, string role, string prompt, CancellationToken ct);

/// <summary>
/// Keeps the story's memory up to date (step 3): summarises the pages that need it, closes the
/// chapters whose last page is written, and rolls the global summary. Each level is computed once
/// — no agent rereads the whole story — and an older story catches up the first time it is needed.
/// </summary>
public sealed class StoryMemoryService
{
    private const string FirstChapterKey = "chapters.firstLength";
    private const string NextChapterKey = "chapters.nextLength";
    private const string FullPagesKey = "narrator.fullPages";

    /// <summary>
    /// Recent pages the narrator gets in full, by default: one. Measured on 29/11/2026, on 8 192 tokens
    /// of context: the server can't keep the narrator's cache between pages (the analysts' calls evict
    /// it), so every token of the prompt is reread — three full pages put the first word at 20-27 s.
    /// </summary>
    public const int DefaultFullPages = 1;

    private readonly IStoryMemoryRepository _memory;
    private readonly IAppSettingsRepository _settings;

    public StoryMemoryService(IStoryMemoryRepository memory, IAppSettingsRepository settings)
    {
        this._memory = memory ?? throw new ArgumentNullException(nameof(memory));
        this._settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>The chapter lengths set on the Paramètres page, or the defaults.</summary>
    public async Task<ChapterSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        var first = int.TryParse(await this._settings.GetAsync(FirstChapterKey, ct), out var f) ? f : ChapterSettings.DefaultFirst;
        var next = int.TryParse(await this._settings.GetAsync(NextChapterKey, ct), out var n) ? n : ChapterSettings.DefaultNext;
        return new ChapterSettings(first, next).Clamped();
    }

    /// <summary>Saves the chapter lengths; chapters already closed keep their pages.</summary>
    public async Task SaveSettingsAsync(ChapterSettings settings, CancellationToken ct = default)
    {
        var s = settings.Clamped();
        await this._settings.SetAsync(FirstChapterKey, s.FirstChapterPages.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        await this._settings.SetAsync(NextChapterKey, s.NextChapterPages.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
    }

    /// <summary>How many recent pages the narrator gets in full (1 to <see cref="StoryContextAssembler.MaxFullPages"/>).</summary>
    public async Task<int> GetFullPagesAsync(CancellationToken ct = default)
        => Math.Clamp(
            int.TryParse(await this._settings.GetAsync(FullPagesKey, ct), out var n) ? n : DefaultFullPages,
            1,
            StoryContextAssembler.MaxFullPages);

    /// <summary>Saves how many recent pages the narrator gets in full.</summary>
    public Task SaveFullPagesAsync(int fullPages, CancellationToken ct = default)
        => this._settings.SetAsync(
            FullPagesKey,
            Math.Clamp(fullPages, 1, StoryContextAssembler.MaxFullPages).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ct);

    /// <summary>The story's memory as it is stored.</summary>
    /// <remarks>
    /// Page 0 is left out (P2, audit C11): it is the run's technical sheet (« Histoire créée : … »),
    /// not a page of the story. Summarised as one, it cost about 150 tokens a page to say « rien ne
    /// se passe encore », and page 1 was asked to continue it. Page 1 starts from the bible's prologue.
    /// </remarks>
    public async Task<StoryMemoryView> LoadAsync(string slotName, CancellationToken ct = default)
        => new(
            [.. (await this._memory.GetPagesAsync(slotName, ct)).Where(p => p.PageIndex > 0)],
            await this._memory.GetChaptersAsync(slotName, ct));

    /// <summary>True when writing page <paramref name="lastWrittenPage"/> closes a chapter (or catches one up).</summary>
    public async Task<bool> WillCloseChapterAsync(string slotName, int lastWrittenPage, CancellationToken ct = default)
        => ChapterPlan.Pending(await this._memory.GetChaptersAsync(slotName, ct), await this.GetSettingsAsync(ct), lastWrittenPage).Count > 0;

    /// <summary>Stores a page's summary.</summary>
    public Task SavePageSummaryAsync(string slotName, int pageIndex, string summary, CancellationToken ct = default)
        => this._memory.SavePageSummaryAsync(slotName, pageIndex, summary, ct);

    /// <summary>
    /// Brings the memory up to page <paramref name="lastWrittenPage"/>: summarises the pages no
    /// closed chapter covers yet, then closes every chapter whose last page is written. Returns the
    /// traces of the agents it ran (none when the memory is already up to date).
    /// </summary>
    public async Task<IReadOnlyList<AgentTraceInfo>> CatchUpAsync(
        string slotName, StoryWorld? world, int lastWrittenPage, AgentRunner run, CancellationToken ct = default)
    {
        var traces = new List<AgentTraceInfo>();
        var view = await this.LoadAsync(slotName, ct);
        var closedUpTo = view.Chapters.LastOrDefault()?.LastPage ?? -1;

        // 1. Page summaries the memory needs and doesn't have (older stories, a failed agent).
        foreach (var page in view.Pages.Where(p => p.PageIndex > closedUpTo && p.PageIndex <= lastWrittenPage && string.IsNullOrWhiteSpace(p.Summary)))
        {
            var trace = await run(AgentType.Summary, $"Résumé de la page {page.PageIndex}", "Résumé d'une page manquant",
                AnalystPrompts.StandalonePageSummary(world, page.PageIndex, page.Text), ct);
            traces.Add(trace);
            if (AnalystPrompts.CleanPageSummary(Usable(trace.Output)) is { } summary)
                await this._memory.SavePageSummaryAsync(slotName, page.PageIndex, summary, ct);
        }

        // 2. Chapters whose last page is written.
        var settings = await this.GetSettingsAsync(ct);
        var pending = ChapterPlan.Pending(view.Chapters, settings, lastWrittenPage);
        if (pending.Count == 0)
            return traces;

        view = await this.LoadAsync(slotName, ct);
        var global = view.Chapters.LastOrDefault()?.GlobalSummary;
        foreach (var span in pending)
        {
            var lines = view.Pages
                .Where(p => p.PageIndex >= span.FirstPage && p.PageIndex <= span.LastPage)
                .Select(p => (p.PageIndex, Summary: Usable(p.Summary) ?? Excerpt(p.Text)))
                .ToList();

            var chapterTrace = await run(AgentType.Summary, $"Chapitre {span.Number}", $"Résumé des pages {span.FirstPage} à {span.LastPage}",
                AnalystPrompts.ChapterSummary(world, span.Number, lines), ct);
            traces.Add(chapterTrace);
            var chapterSummary = Usable(chapterTrace.Output) ?? string.Join(" ", lines.Select(l => l.Summary));

            var globalTrace = await run(AgentType.Summary, "Résumé global", $"Toute l'histoire, chapitre {span.Number} compris",
                AnalystPrompts.GlobalSummary(world, global, span.Number, chapterSummary), ct);
            traces.Add(globalTrace);
            global = Usable(globalTrace.Output) ?? string.Join("\n\n", new[] { global, chapterSummary }.Where(s => !string.IsNullOrWhiteSpace(s)));

            await this._memory.SaveChapterAsync(
                new ClosedChapter(slotName, span.Number, span.FirstPage, span.LastPage, chapterSummary, global!), ct);
        }

        return traces;
    }

    /// <summary>An agent's output worth storing: null when it failed.</summary>
    private static string? Usable(string? output)
        => string.IsNullOrWhiteSpace(output) || output.StartsWith('(') ? null : output.Trim();

    /// <summary>A page reduced to its first lines, when even its summary failed.</summary>
    private static string Excerpt(string text) => text.Length <= 300 ? text.Trim() : text[..300].Trim() + "…";
}
