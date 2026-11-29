namespace Narratum.Persistence;

using Microsoft.EntityFrameworkCore;

using Narratum.Core;

/// <summary>
/// EF Core implementation of <see cref="IStoryMemoryRepository"/>: page summaries live on the
/// pages, closed chapters in their own table. One short-lived context per operation.
/// </summary>
public sealed class StoryMemoryRepository : IStoryMemoryRepository
{
    private readonly IDbContextFactory<NarrativumDbContext> _contextFactory;

    public StoryMemoryRepository(IDbContextFactory<NarrativumDbContext> contextFactory)
        => this._contextFactory = contextFactory;

    public async Task<IReadOnlyList<PageDigest>> GetPagesAsync(string slotName, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        return await db.PageSnapshots
            .AsNoTracking()
            .Where(p => p.SlotName == slotName)
            .OrderBy(p => p.PageIndex)
            .Select(p => new PageDigest(p.PageIndex, p.NarrativeText ?? string.Empty, p.PageSummary, p.SerializedSecrets))
            .ToListAsync(ct);
    }

    public async Task SavePageSummaryAsync(string slotName, int pageIndex, string summary, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var page = await db.PageSnapshots.FirstOrDefaultAsync(p => p.SlotName == slotName && p.PageIndex == pageIndex, ct);
        if (page is null)
            return;

        db.Entry(page).CurrentValues.SetValues(page with { PageSummary = summary });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ClosedChapter>> GetChaptersAsync(string slotName, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        return await db.StoryChapters
            .AsNoTracking()
            .Where(c => c.SlotName == slotName)
            .OrderBy(c => c.Number)
            .Select(c => new ClosedChapter(c.SlotName, c.Number, c.FirstPage, c.LastPage, c.Summary, c.GlobalSummary, c.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task SaveChapterAsync(ClosedChapter chapter, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var entity = new StoryChapterEntity
        {
            SlotName = chapter.SlotName,
            Number = chapter.Number,
            FirstPage = chapter.FirstPage,
            LastPage = chapter.LastPage,
            Summary = chapter.Summary,
            GlobalSummary = chapter.GlobalSummary,
            CreatedAt = chapter.CreatedAt == default ? DateTime.UtcNow : chapter.CreatedAt,
        };

        var row = await db.StoryChapters.FirstOrDefaultAsync(c => c.SlotName == chapter.SlotName && c.Number == chapter.Number, ct);
        if (row is null)
            db.StoryChapters.Add(entity);
        else
            db.Entry(row).CurrentValues.SetValues(entity);

        await db.SaveChangesAsync(ct);
    }
}
