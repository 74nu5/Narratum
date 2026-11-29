namespace Narratum.Core;

/// <summary>
/// The story's memory (step 3 of the LM Studio design): one summary per page, and closed chapters
/// with their summary and the rolling global summary. Each level is computed once, so no agent
/// ever rereads the whole story.
/// </summary>
public interface IStoryMemoryRepository
{
    /// <summary>Every page of a story, in order, with its text and its summary when it has one.</summary>
    Task<IReadOnlyList<PageDigest>> GetPagesAsync(string slotName, CancellationToken ct = default);

    /// <summary>Stores a page's summary.</summary>
    Task SavePageSummaryAsync(string slotName, int pageIndex, string summary, CancellationToken ct = default);

    /// <summary>The story's closed chapters, in order.</summary>
    Task<IReadOnlyList<ClosedChapter>> GetChaptersAsync(string slotName, CancellationToken ct = default);

    /// <summary>Stores a closed chapter (replacing one with the same number).</summary>
    Task SaveChapterAsync(ClosedChapter chapter, CancellationToken ct = default);
}

/// <summary>A page as the memory sees it.</summary>
/// <param name="PageIndex">Its index (0 is the opening).</param>
/// <param name="Text">Its prose.</param>
/// <param name="Summary">Its summary, or null when not written yet.</param>
/// <param name="SecretsJson">The secrets found on the page (JSON), or null.</param>
public sealed record PageDigest(int PageIndex, string Text, string? Summary, string? SecretsJson = null);

/// <summary>A closed chapter.</summary>
/// <param name="SlotName">The story.</param>
/// <param name="Number">1 for the first chapter.</param>
/// <param name="FirstPage">Its first page.</param>
/// <param name="LastPage">Its last page.</param>
/// <param name="Summary">What happened in it.</param>
/// <param name="GlobalSummary">The whole story up to its end: the previous global summary merged with this chapter.</param>
/// <param name="CreatedAt">When it was closed.</param>
public sealed record ClosedChapter(
    string SlotName,
    int Number,
    int FirstPage,
    int LastPage,
    string Summary,
    string GlobalSummary,
    DateTime CreatedAt = default);
