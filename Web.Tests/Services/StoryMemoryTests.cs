using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Narratum.Core;
using Narratum.Orchestration.Stages;
using Narratum.Persistence;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The story's memory (step 3): chapters (D8), summaries at three levels, and the narrator's
/// context under a token budget. The memory runs on the real repositories over in-memory SQLite;
/// the analysis agents are a fake runner.
/// </summary>
public sealed class StoryMemoryTests : IDisposable
{
    private const string Slot = "slot-1";

    private readonly SqliteConnection _connection;
    private readonly SharedConnectionContextFactory _factory;
    private readonly StoryMemoryService _service;

    public StoryMemoryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _factory = new SharedConnectionContextFactory(new DbContextOptionsBuilder<NarrativumDbContext>().UseSqlite(_connection).Options);
        using (var db = _factory.CreateDbContext())
            db.Database.EnsureCreated();

        _service = new StoryMemoryService(new StoryMemoryRepository(_factory), new AppSettingsRepository(_factory));
    }

    public void Dispose() => _connection.Dispose();

    private sealed class SharedConnectionContextFactory(DbContextOptions<NarrativumDbContext> options) : IDbContextFactory<NarrativumDbContext>
    {
        public NarrativumDbContext CreateDbContext() => new(options);
    }

    private void AddPages(int upTo, Func<int, string?>? summary = null)
    {
        using var db = _factory.CreateDbContext();
        for (var i = 0; i <= upTo; i++)
        {
            db.PageSnapshots.Add(new PageSnapshotEntity
            {
                Id = Guid.NewGuid(),
                SlotName = Slot,
                PageIndex = i,
                GeneratedAt = DateTime.UtcNow,
                SerializedState = "{}",
                NarrativeText = $"Texte de la page {i}.",
                PageSummary = summary?.Invoke(i),
            });
        }

        db.SaveChanges();
    }

    private StoryRepository Repository() => new(_factory, new Moq.Mock<ISnapshotService>().Object);

    /// <summary>A runner that answers « résumé de … » and records what it was asked.</summary>
    private static AgentRunner Runner(List<string> calls) => (agent, name, role, prompt, ct) =>
    {
        calls.Add(name);
        return Task.FromResult(new AgentTraceInfo(name, role, $"résumé de {name}", 10));
    };

    // ---------- Chapter plan (D8) ----------

    [Fact]
    public void ChapterPlan_FirstChapterRunsFromTheOpeningToPage8_ThenEvery6()
    {
        var settings = new ChapterSettings();

        var pending = ChapterPlan.Pending([], settings, lastWrittenPage: 20);

        pending.Should().Equal(new ChapterSpan(1, 0, 8), new ChapterSpan(2, 9, 14), new ChapterSpan(3, 15, 20));
        ChapterPlan.Pending([], settings, lastWrittenPage: 7).Should().BeEmpty();
    }

    [Fact]
    public void ChapterPlan_FollowsTheLastClosedChapter_WhenTheSettingsChange()
    {
        var closed = new[] { new ClosedChapter(Slot, 1, 0, 8, "c1", "g1") };

        ChapterPlan.Next(closed, new ChapterSettings(10, 4)).Should().Be(new ChapterSpan(2, 9, 12));
    }

    [Fact]
    public void ChapterSettings_AreKeptWithinBounds()
        => new ChapterSettings(0, 500).Clamped().Should().Be(new ChapterSettings(ChapterSettings.MinPages, ChapterSettings.MaxPages));

    // ---------- Memory view ----------

    [Fact]
    public void View_SummaryTextBeforeAPage_IsTheGlobalSummaryThenTheOpenChapter()
    {
        var pages = Enumerable.Range(0, 12).Select(i => new PageDigest(i, $"texte {i}", $"résumé {i}")).ToList();
        var view = new StoryMemoryView(pages, [new ClosedChapter(Slot, 1, 0, 8, "chapitre 1", "global après 1")]);

        var text = view.SummaryTextBefore(11);

        text.Should().StartWith("RÉSUMÉ DE L'HISTOIRE (chapitres clos) :\nglobal après 1");
        text.Should().Contain("- Page 9 : résumé 9").And.Contain("- Page 10 : résumé 10");
        text.Should().NotContain("résumé 8", "page 8 is in the closed chapter").And.NotContain("résumé 11");
    }

    // ---------- Token estimate ----------

    [Fact]
    public void TokenEstimator_StartsAt3Point5CharsPerToken_ThenLearnsFromTheServer()
    {
        var estimator = new TokenEstimator();
        estimator.Estimate("m", new string('a', 350)).Should().Be(100);

        estimator.Observe("m", chars: 4000, tokens: 1000);
        estimator.CharsPerToken("m").Should().Be(4.0, "the first real count replaces the default");

        estimator.Observe("m", chars: 3000, tokens: 1000);
        estimator.CharsPerToken("m").Should().BeApproximately(3.7, 0.001, "later counts are smoothed");
        estimator.CharsPerToken("other").Should().Be(TokenEstimator.DefaultCharsPerToken);
    }

    // ---------- Context under budget (3.C) ----------

    private static StoryMemoryView LongStory(int pages = 12, int pageChars = 2000)
        => new(
            [.. Enumerable.Range(0, pages).Select(i => new PageDigest(i, new string('x', pageChars - 10) + $" page {i:00}.", $"résumé {i}"))],
            [new ClosedChapter(Slot, 1, 0, 8, "chapitre 1", "le global")]);

    private static int Estimate(string text) => (int)Math.Ceiling(text.Length / 3.5);

    [Fact]
    public void Budget_IsTheLoadedContextMinusTheAnswerMinus15Percent()
        => StoryContextAssembler.Budget(8192, 1200).Should().Be(5943);

    [Fact]
    public void Assemble_WithRoom_GivesUpTo3PagesInFull_AndSummarisesTheRestOfTheChapter()
    {
        var result = StoryContextAssembler.Assemble(LongStory(), budget: 100_000, fixedTokens: 500, Estimate);

        result.FullPages.Should().Be(StoryContextAssembler.MaxFullPages);
        result.Section.Should().Contain("le global").And.Contain("--- Page 9 ---").And.Contain("--- Page 11 ---");
        result.SummaryLines.Should().Be(0, "pages 9 to 11 are given in full, and 0 to 8 are in the closed chapter");
        result.Section.Should().NotContain("--- Page 8 ---");
    }

    [Fact]
    public void Assemble_UnderATightBudget_KeepsTheLastPage_AndSummariesForTheOthers()
    {
        var result = StoryContextAssembler.Assemble(LongStory(), budget: 1100, fixedTokens: 300, Estimate);

        result.FullPages.Should().Be(1);
        result.Section.Should().Contain("--- Page 11 ---").And.Contain("- Page 9 : résumé 9").And.Contain("- Page 10 : résumé 10");
        result.EstimatedTokens.Should().BeLessThanOrEqualTo(1100);
        result.LatestPageCut.Should().BeFalse();
    }

    [Fact]
    public void Assemble_WhenEvenOnePageIsTooMuch_ShortensItFromItsStart_AndKeepsTheGlobalSummary()
    {
        var result = StoryContextAssembler.Assemble(LongStory(pageChars: 20_000), budget: 2000, fixedTokens: 300, Estimate);

        result.LatestPageCut.Should().BeTrue();
        result.Section.Should().Contain("le global").And.EndWith("page 11.");
        result.EstimatedTokens.Should().BeLessThanOrEqualTo(2000);
        result.Describe().Should().Contain("dernière page raccourcie");
    }

    [Fact]
    public void Assemble_WithOneFullPage_SummarisesTheOthers()
    {
        var result = StoryContextAssembler.Assemble(LongStory(), budget: 100_000, fixedTokens: 500, Estimate, maxFullPages: 1);

        result.FullPages.Should().Be(1);
        result.Section.Should().Contain("--- Page 11 ---").And.NotContain("--- Page 10 ---");
        result.Section.Should().Contain("- Page 9 : résumé 9").And.Contain("- Page 10 : résumé 10");
    }

    [Fact]
    public async Task FullPagesSetting_DefaultsTo1_AndStaysWithinBounds()
    {
        (await _service.GetFullPagesAsync()).Should().Be(StoryMemoryService.DefaultFullPages);

        await _service.SaveFullPagesAsync(2);
        (await _service.GetFullPagesAsync()).Should().Be(2);

        await _service.SaveFullPagesAsync(9);
        (await _service.GetFullPagesAsync()).Should().Be(StoryContextAssembler.MaxFullPages);
    }

    [Fact]
    public void Assemble_OrdersTheContextFromWhatChangesLeastToWhatChangesMost()
    {
        var result = StoryContextAssembler.Assemble(
            LongStory(), budget: 100_000, fixedTokens: 500, Estimate, maxFullPages: 1, afterGlobal: "FILS CACHÉS :\n- un secret");

        var s = result.Section;
        var order = new[] { "le global", "FILS CACHÉS", "- Page 9 : résumé 9", "--- Page 11 ---" }.Select(x => s.IndexOf(x, StringComparison.Ordinal)).ToList();
        order.Should().OnlyContain(i => i >= 0).And.BeInAscendingOrder();
        result.SummaryText.Should().NotContain("FILS CACHÉS", "the analysts never see the hidden secrets through the summaries");
    }

    [Fact]
    public void Assemble_WithSecrets_OnlyGrowsFromOnePageToTheNext()
    {
        static string Secret(string content) => System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new Narratum.Orchestration.Models.StorySecret(content, "plot", false),
            new Narratum.Orchestration.Models.StorySecret("révélé", "plot", true),
        });
        PageDigest Page(int i) => new(i, $"Texte de la page {i}.", $"résumé {i}", Secret($"secret {i}"));
        var chapter = new ClosedChapter(Slot, 1, 0, 8, "c1", "le global");
        var before = new StoryMemoryView([.. Enumerable.Range(0, 12).Select(Page)], [chapter]);
        var after = new StoryMemoryView([.. Enumerable.Range(0, 13).Select(Page)], [chapter]);

        var first = StoryContextAssembler.Assemble(before, 100_000, 500, Estimate, maxFullPages: 1, afterGlobal: "FILS CACHÉS DES CHAPITRES CLOS", withSecrets: true).Section;
        var second = StoryContextAssembler.Assemble(after, 100_000, 500, Estimate, maxFullPages: 1, afterGlobal: "FILS CACHÉS DES CHAPITRES CLOS", withSecrets: true).Section;

        first.Should().Contain("- Page 10 : résumé 10 — en secret : secret 10").And.NotContain("révélé");
        first.Should().Contain("--- Page 11 ---\nTexte de la page 11.\n=== NOTES CACHÉES ===\n- secret 11");
        var stable = first[..first.IndexOf("PAGES RÉCENTES", StringComparison.Ordinal)].TrimEnd();
        second.Should().StartWith(stable, "the next page's prompt only adds a line before the latest page");
    }

    [Fact]
    public void Assemble_AShortStory_HasNoSummaryYet()
    {
        var memory = new StoryMemoryView([new PageDigest(0, "Ouverture.", null), new PageDigest(1, "Page un.", null)], []);

        var result = StoryContextAssembler.Assemble(memory, budget: 5000, fixedTokens: 300, Estimate);

        result.SummaryText.Should().BeNull();
        result.FullPages.Should().Be(2);
    }

    // ---------- Catch-up (3.2 to 3.4) ----------

    [Fact]
    public async Task CatchUp_ClosesTheFirstChapterAtPage8_FromItsPageSummaries()
    {
        AddPages(8, i => $"résumé {i}");
        var calls = new List<string>();

        var traces = await _service.CatchUpAsync(Slot, null, lastWrittenPage: 8, Runner(calls));

        calls.Should().Equal("Chapitre 1", "Résumé global");
        traces.Should().HaveCount(2);
        var chapter = (await _service.LoadAsync(Slot)).Chapters.Should().ContainSingle().Subject;
        chapter.Should().BeEquivalentTo(new { Number = 1, FirstPage = 0, LastPage = 8, Summary = "résumé de Chapitre 1", GlobalSummary = "résumé de Résumé global" });
    }

    [Fact]
    public async Task CatchUp_AnOlderStory_SummarisesItsPagesOnce_ThenClosesItsChapters()
    {
        AddPages(16);
        var calls = new List<string>();

        await _service.CatchUpAsync(Slot, null, lastWrittenPage: 16, Runner(calls));

        calls.Count(c => c.StartsWith("Résumé de la page")).Should().Be(16, "page 0 is the run's technical sheet, not a page of the story (P2, C11)");
        calls.Where(c => c.StartsWith("Chapitre")).Should().Equal("Chapitre 1", "Chapitre 2");
        (await _service.LoadAsync(Slot)).Chapters.Select(c => (c.FirstPage, c.LastPage)).Should().Equal((0, 8), (9, 14));

        calls.Clear();
        await _service.CatchUpAsync(Slot, null, lastWrittenPage: 16, Runner(calls));
        calls.Should().BeEmpty("everything is already summarised");
    }

    [Fact]
    public async Task CatchUp_ReadsTheChapterLengthsFromTheSettings()
    {
        await _service.SaveSettingsAsync(new ChapterSettings(4, 3));
        AddPages(7, i => $"résumé {i}");

        await _service.CatchUpAsync(Slot, null, lastWrittenPage: 7, Runner([]));

        (await _service.LoadAsync(Slot)).Chapters.Select(c => (c.FirstPage, c.LastPage)).Should().Equal((0, 4), (5, 7));
        (await _service.GetSettingsAsync()).Should().Be(new ChapterSettings(4, 3));
    }

    // ---------- Rewriting the past ----------

    [Fact]
    public async Task DeletingPages_DropsTheChaptersThatRanPastTheCut()
    {
        AddPages(16, i => $"résumé {i}");
        await _service.CatchUpAsync(Slot, null, lastWrittenPage: 16, Runner([]));

        await Repository().TruncatePagesAfterAsync(Slot, 10);

        (await _service.LoadAsync(Slot)).Chapters.Select(c => c.Number).Should().Equal(1);
    }

    [Fact]
    public async Task RewritingAPage_ForgetsItsSummary_AndTheChaptersBuiltOnIt()
    {
        AddPages(16, i => $"résumé {i}");
        await _service.CatchUpAsync(Slot, null, lastWrittenPage: 16, Runner([]));

        await Repository().UpdatePageTextAsync(Slot, 5, "Nouveau texte.");

        var view = await _service.LoadAsync(Slot);
        view.Chapters.Should().BeEmpty();
        view.Pages.Single(p => p.PageIndex == 5).Summary.Should().BeNull();
        view.Pages.Single(p => p.PageIndex == 4).Summary.Should().Be("résumé 4");
    }
}
