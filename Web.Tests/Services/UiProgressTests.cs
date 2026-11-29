using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Narratum.Llm.Azure;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The generation page's progress (label and Expert timeline), the « Local » subscription and the
/// model labels.
/// </summary>
public sealed class UiProgressTests
{
    // ---------- Timeline, live ----------

    [Fact]
    public void Planned_ListsEveryStepOfAPage_PendingAndInOrder()
    {
        GenerationTimeline.Planned(withImage: false).Select(s => s.Key).Should().Equal(
            "memoire", "narrateur", "enregistrement", "coherence", "resume", "personnages", "choix", "secrets");
        GenerationTimeline.Planned(withImage: true).Select(s => s.Key).Should().EndWith("image");
        GenerationTimeline.Planned(withImage: false).Should().OnlyContain(s => s.State == TimelineStepState.Pending);
    }

    [Fact]
    public void Apply_StartsThenEndsAStep_WithItsMeasures()
    {
        var steps = GenerationTimeline.Planned(withImage: false);

        GenerationTimeline.Apply(steps, new GenerationProgress(GenerationTimeline.Narrator));
        steps.Single(s => s.Key == "narrateur").State.Should().Be(TimelineStepState.Running);

        GenerationTimeline.Apply(steps, new GenerationProgress(
            GenerationTimeline.Narrator,
            new AgentTraceInfo("Narrateur", "rôle", "texte", 17_500, "m", PromptTokens: 2180, CompletionTokens: 472, FirstTokenMs: 6000)));

        var narrator = steps.Single(s => s.Key == "narrateur");
        narrator.State.Should().Be(TimelineStepState.Done);
        narrator.Details().Should().Be("17,5 s · 1er mot à 6,0 s · 472 tokens · 41 tokens/s · prompt 2 180".Replace(" 180", " 180"));
    }

    [Fact]
    public void Apply_TheSheetsStep_ComesRightAfterTheCharacters()
    {
        var steps = GenerationTimeline.Planned(withImage: false);

        GenerationTimeline.Apply(steps, new GenerationProgress(GenerationTimeline.Sheets));

        steps.Select(s => s.Key).Should().Equal(
            "memoire", "narrateur", "enregistrement", "coherence", "resume", "personnages", "fiches", "choix", "secrets");
        steps.Single(s => s.Key == "fiches").Name.Should().Be("Fiches complétées");
    }

    [Fact]
    public void Apply_AnUnplannedStep_IsAddedAtTheEnd()
    {
        var steps = GenerationTimeline.Planned(withImage: false);

        GenerationTimeline.Apply(steps, new GenerationProgress(GenerationTimeline.Chapter));

        steps[^1].Name.Should().Be("Clôture du chapitre");
        steps[^1].State.Should().Be(TimelineStepState.Running);
    }

    [Fact]
    public void RunningLabel_SaysWhatIsHappening()
    {
        GenerationTimeline.RunningLabel(GenerationTimeline.Narrator).Should().Be("Le narrateur écrit…");
        GenerationTimeline.RunningLabel("inconnu").Should().Be("Génération en cours…");
    }

    // ---------- Timeline, from a stored page ----------

    [Fact]
    public void FromTraces_RebuildsThePageSteps()
    {
        var traces = new List<AgentTraceInfo>
        {
            new("Résumé de la page 3", "rattrapage", "r", 4000, "m", 900, 100),
            new("Mémoire", "Résumés transmis au narrateur", "le global", 0),
            new("Contexte", "Budget du narrateur", "2 204 / 5 943 tokens estimés (37 %) · 1 page intégrale", 0, "m"),
            new("Narrateur", "prose", "texte", 17_500, "m", 2180, 472, 6000),
            new("Paramètres", "envoyés", "température 0,8", 0, "m"),
            new("Enregistrement", "Page enregistrée", "Page 22", 40),
            new("Résumé de page", "r", "r", 7300, "m", 2200, 106),
            new("Cohérence", "c", "Aucune incohérence", 6600, "m", 2300, 8),
            new("Personnages", "p", "• Livia", 21_900, "m", 2600, 235),
            new("Choix", "c", "• a", 5700, "m", 2300, 195),
            new("Secrets", "s", "• b", 5300, "m", 2300, 185),
            new("Chapitre 4", "pages 21 à 26", "c4", 7200, "m", 900, 167),
            new("Résumé global", "global", "g", 11_000, "m", 1500, 329),
        };

        var steps = GenerationTimeline.FromTraces(traces);

        steps.Select(s => s.Name).Should().Equal(
            "Mémoire", "Narrateur", "Enregistrement", "Résumé de page", "Cohérence", "Scène et personnages", "Choix", "Secrets", "Clôture du chapitre");
        steps.Should().OnlyContain(s => s.State == TimelineStepState.Done);
        steps[0].DurationMs.Should().Be(4000, "the catch-up before the narrator is the memory step");
        steps[1].Note.Should().Be("2 204 / 5 943 tokens estimés (37 %)");
        steps[^1].DurationMs.Should().Be(18_200);
        steps[^1].CompletionTokens.Should().Be(496);
        steps[^1].Note.Should().Be("Chapitre 4");
    }

    [Fact]
    public void FromTraces_TheHiddenDirective_IsNotAStep()
        => GenerationTimeline.FromTraces(
            [
                new("Narrateur", "p", "t", 10_300),
                new(GenerationTimeline.DirectiveAgent, "consigne", "Un orage éclate.", 0),
                new("Enregistrement", "Page enregistrée", "Page 4", 40),
            ])
            .Select(s => s.Name).Should().Equal("Narrateur", "Enregistrement");

    [Fact]
    public void FromTraces_OfAnOldPage_WithoutMeasures_StillReads()
        => GenerationTimeline.FromTraces([new("Résumé", "r", "r", 36_100), new("Narrateur", "p", "t", 10_300)])
            .Select(s => s.Name).Should().Equal("Mémoire", "Narrateur");

    // ---------- « Local » subscription ----------

    [Fact]
    public async Task LocalOnly_OffersNoAzureModel_AndNeverCallsAzure()
    {
        var directory = new Mock<IAzureFoundryDirectory>(MockBehavior.Strict);
        var state = new AzureFoundryState(directory.Object, NullLogger<AzureFoundryState>.Instance);

        state.SetCurrentSubscription(AzureFoundryState.LocalOnly);

        state.IsLocalOnly.Should().BeTrue();
        (await state.GetAzureModelsAsync()).Should().BeEmpty();
        (await state.GetAzureImageModelsAsync()).Should().BeEmpty();
    }

    // ---------- Model labels ----------

    [Theory]
    [InlineData("lmstudio:thedrummer_cydonia-24b-v4.3@iq3_xxs", "🖥 thedrummer_cydonia-24b-v4.3@iq3_xxs · LM Studio")]
    [InlineData("phi-4-mini", "💻 phi-4-mini · Foundry Local")]
    public void Badge_NamesTheServer(string modelId, string expected)
        => ModelDisplay.Badge(modelId, []).Should().Be(expected);

    [Fact]
    public void Badge_OfAFoundryModelFromTheCatalogue_IsNotRepeated()
        => ModelDisplay.Badge("phi", [new ModelOption("phi", "💻 phi-4-mini · CPU · en cache · Foundry Local")])
            .Should().Be("💻 phi-4-mini · CPU · en cache · Foundry Local");
}
