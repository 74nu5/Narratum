using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Narratum.Core;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Stages;
using Narratum.Persistence;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// Model profiles (decision D2), page settings and the last writer (decision D4), on the real
/// repositories over an in-memory SQLite database.
/// </summary>
public sealed class ModelProfileServiceTests : IDisposable
{
    private const string LmStudioModel = "lmstudio:cydonia-24b-v4.3";
    private const string AzureModel = "azure:https://example.openai.azure.com/::gpt-4o";

    private readonly SqliteConnection _connection;
    private readonly ModelProfileService _service;

    public ModelProfileServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<NarrativumDbContext>().UseSqlite(_connection).Options;
        var factory = new SharedConnectionContextFactory(options);
        using (var db = factory.CreateDbContext())
            db.Database.EnsureCreated();

        _service = new ModelProfileService(new ModelProfileRepository(factory), new AppSettingsRepository(factory));
    }

    public void Dispose() => _connection.Dispose();

    private sealed class SharedConnectionContextFactory(DbContextOptions<NarrativumDbContext> options)
        : IDbContextFactory<NarrativumDbContext>
    {
        public NarrativumDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public async Task BuildAsync_NoProfile_UsesAgentTemperatureAndDefaults()
    {
        var p = await _service.BuildAsync(AzureModel, AgentType.Choice, 0.3, pageOverride: null);

        p.Temperature.Should().Be(0.3);
        p.TopP.Should().Be(LlmParameters.Default.TopP);
        p.MaxTokens.Should().Be(LlmParameters.Default.MaxTokens);
        p.TopK.Should().BeNull();
        p.RepeatPenalty.Should().BeNull("only LM Studio accepts repeat_penalty");
    }

    [Fact]
    public async Task BuildAsync_LmStudioModelWithoutProfile_AppliesTheDefaultRepeatPenalty()
    {
        var p = await _service.BuildAsync(LmStudioModel, AgentType.Narrator, 0.8, pageOverride: null);

        p.RepeatPenalty.Should().Be(ModelProfileService.DefaultLmStudioRepeatPenalty);
    }

    [Fact]
    public async Task BuildAsync_Profile_OverridesDefaultsAndKeepsEmptyFields()
    {
        await _service.SaveProfileAsync(new ModelProfile(LmStudioModel, Temperature: 1.1, TopP: null, TopK: 40,
            RepeatPenalty: 1.05, PresencePenalty: null, FrequencyPenalty: null, MaxTokens: 1500, Seed: null));

        var narrator = await _service.BuildAsync(LmStudioModel, AgentType.Narrator, 0.7, pageOverride: null);
        var p = await _service.BuildAsync(LmStudioModel, AgentType.Summary, 0.3, pageOverride: null);

        narrator.Temperature.Should().Be(1.1, "the profile's temperature is the writer's");
        p.Temperature.Should().Be(0.3, "an analysis agent keeps its own temperature");
        p.TopP.Should().Be(LlmParameters.Default.TopP, "an empty profile field keeps the layer below");
        p.TopK.Should().Be(40);
        p.RepeatPenalty.Should().Be(1.05);
        p.MaxTokens.Should().Be(1500);
    }

    [Fact]
    public async Task BuildAsync_PageOverride_AppliesToTheNarratorOnly()
    {
        await _service.SaveProfileAsync(new ModelProfile(LmStudioModel, 0.9, null, null, null, null, null, null, null));
        var page = new SamplingOverride(Temperature: 1.3, TopP: 0.95, TopK: 64, RepeatPenalty: 1.2,
            PresencePenalty: 0.4, FrequencyPenalty: 0.2, MaxTokens: 2000, Seed: 42);

        var narrator = await _service.BuildAsync(LmStudioModel, AgentType.Narrator, 0.8, page);
        var choices = await _service.BuildAsync(LmStudioModel, AgentType.Choice, 0.5, page);

        narrator.Temperature.Should().Be(1.3);
        narrator.TopP.Should().Be(0.95);
        narrator.TopK.Should().Be(64);
        narrator.RepeatPenalty.Should().Be(1.2);
        narrator.PresencePenalty.Should().Be(0.4);
        narrator.FrequencyPenalty.Should().Be(0.2);
        narrator.MaxTokens.Should().Be(2000);
        narrator.Seed.Should().Be(42);

        choices.Temperature.Should().Be(0.5, "neither the page settings nor the profile's temperature reach the other agents");
        choices.Seed.Should().BeNull();
    }

    [Fact]
    public async Task MinP_IsStoredAndLayeredLikeTheOtherKnobs()
    {
        await _service.SaveProfileAsync(new ModelProfile(LmStudioModel, Temperature: 0.8, TopP: 1, TopK: 40,
            RepeatPenalty: 1.05, MaxTokens: 1200, MinP: 0.08));

        (await _service.GetProfileAsync(LmStudioModel))!.MinP.Should().Be(0.08);

        var fromProfile = await _service.BuildAsync(LmStudioModel, AgentType.Narrator, 0.7, pageOverride: null);
        fromProfile.MinP.Should().Be(0.08);
        ModelProfileService.Describe(fromProfile).Should()
            .Be("température 0,8 · top-p 1 · tokens max 1200 · top-k 40 · min-p 0,08 · pénalité de répétition 1,05");

        var fromPage = await _service.BuildAsync(LmStudioModel, AgentType.Narrator, 0.7, new SamplingOverride(MinP: 0.12));
        fromPage.MinP.Should().Be(0.12);
    }

    [Fact]
    public async Task SaveProfileAsync_Twice_UpdatesTheSameRow()
    {
        await _service.SaveProfileAsync(new ModelProfile(LmStudioModel, 0.9, null, null, null, null, null, null, null));
        await _service.SaveProfileAsync(new ModelProfile(LmStudioModel, 0.6, 0.8, null, null, null, null, null, 7));

        var profile = await _service.GetProfileAsync(LmStudioModel);

        profile.Should().NotBeNull();
        profile!.Temperature.Should().Be(0.6);
        profile.TopP.Should().Be(0.8);
        profile.Seed.Should().Be(7);
        profile.UpdatedAt.Should().BeAfter(DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task ResetProfileAsync_ForgetsTheProfile()
    {
        await _service.SaveProfileAsync(new ModelProfile(LmStudioModel, 0.9, null, null, null, null, null, null, null));

        await _service.ResetProfileAsync(LmStudioModel);

        (await _service.GetProfileAsync(LmStudioModel)).Should().BeNull();
        await _service.Invoking(s => s.ResetProfileAsync(LmStudioModel)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task LastWriterModel_IsRememberedAndReplaced()
    {
        (await _service.GetLastWriterModelAsync()).Should().BeNull();

        await _service.SetLastWriterModelAsync(LmStudioModel);
        await _service.SetLastWriterModelAsync(AzureModel);
        await _service.SetLastWriterModelAsync("   ");

        (await _service.GetLastWriterModelAsync()).Should().Be(AzureModel, "a blank id is ignored");
    }

    [Fact]
    public async Task LastAnalystModel_EmptyMeansTheWriter()
    {
        (await _service.GetLastAnalystModelAsync()).Should().BeNull("by default the writer analyses too");

        await _service.SetLastAnalystModelAsync(LmStudioModel);
        (await _service.GetLastAnalystModelAsync()).Should().Be(LmStudioModel);

        await _service.SetLastAnalystModelAsync(null);
        (await _service.GetLastAnalystModelAsync()).Should().BeNull("choosing « = l'écrivain » again is remembered too");
    }

    [Fact]
    public async Task SubscriptionChoice_IsRemembered_LocalIncluded()
    {
        (await _service.GetSubscriptionChoiceAsync()).Should().BeNull();

        await _service.SetSubscriptionChoiceAsync(AzureFoundryState.LocalOnly);

        (await _service.GetSubscriptionChoiceAsync()).Should().Be("local");
    }

    [Fact]
    public void Describe_ListsOnlyTheValuesSent()
    {
        var text = ModelProfileService.Describe(LlmParameters.Default with { Temperature = 0.85, RepeatPenalty = 1.1 });

        text.Should().Be("température 0,85 · top-p 0,9 · tokens max 1024 · pénalité de répétition 1,1");
    }
}
