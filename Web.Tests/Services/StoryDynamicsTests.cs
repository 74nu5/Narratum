using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Narratum.Web.Services.Prompting;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// A universe's pace and counters (P3 of the prompt audit, C5). Seen in the test of 30/11/2026:
/// « une tension et un intérêt qui montent » on every page made the story escalate page after page.
/// </summary>
public sealed class StoryDynamicsTests
{
    [Theory]
    [InlineData(StoryDynamics.Slow, "Un rythme lent : la scène prend son temps", "qui laisse vivre la scène")]
    [InlineData(StoryDynamics.Medium, "Un rythme mesuré : chaque page fait avancer la scène d'un pas, sans rebondissement forcé", "qui fait avancer l'histoire pas à pas")]
    [InlineData(StoryDynamics.Fast, "Un rythme soutenu : chaque page apporte une avancée nette ou une tension nouvelle", "qui fait avancer l'histoire, en respectant")]
    public void EachPace_HasItsWording_AndNoneAsksTheTensionToRiseOnEveryPage(string pace, string bullet, string closing)
    {
        var user = PromptTemplates.Messages("narrateur/page", new()
        {
            ["monde"] = "Le Cabinet Delorme",
            ["rythme"] = pace,
            ["memoire"] = "PAGES RÉCENTES : …",
            ["action"] = "Agir",
            ["consigneNotes"] = NarratorNotes.Instruction,
            ["rappelNotes"] = NarratorNotes.Reminder,
            ["francais"] = AnalystPrompts.FrenchOnly,
        })[1].Text;

        user.Should().Contain(bullet).And.Contain(closing).And.NotContain("Une tension et un intérêt qui montent");
    }

    [Fact]
    public void APace_DefaultsToMedium()
    {
        StoryDynamics.PaceOf(null).Should().Be(StoryDynamics.Medium);
        StoryDynamics.PaceOf(new StoryDynamics("n'importe quoi")).Should().Be(StoryDynamics.Medium);
        StoryDynamicsDraft.From(null).ToDynamics().Should().BeNull("a medium pace and no counter is nothing to store");
    }

    private static readonly StoryCounter Suspicion = new("Soupçons", 0, "+1 quand Delorme ment", OnlyUp: true);

    private const string Page = "Delorme hésite. « Je ne sais rien de ce testament », ment-il. Claire le fixe.";

    private static RegisterOutcome Apply(SceneState before, params CounterReading[] readings)
        => CharacterRegister.Apply(
            new RegisterInput([], before, SceneSettings.Default, 3, Page, [], [], [], Counters: [Suspicion]),
            new SceneReport(new SceneUpdate(10, "minute", null, []), [], []),
            readings.Length == 0 ? null : readings);

    private static CounterReading Reading(string name, params (string Passage, int Change)[] moments)
        => new(name, [.. moments.Select(m => new CounterMoment(m.Passage, null, "esquive", m.Change))]);

    [Fact]
    public void ACounter_MovesByItsProvedPassages_Bounded_AndNeverDownWhenItOnlyGoesUp()
    {
        var before = new SceneState(0, "Bureau", [], new Dictionary<string, int> { ["Soupçons"] = 1 });

        Apply(before, Reading("soupçons", ("« Je ne sais rien de ce testament », ment-il.", 1))).Scene.Counters!["Soupçons"].Should().Be(2);
        Apply(before, Reading("Soupçons", ("Delorme hésite.", 1), ("« Je ne sais rien de ce testament », ment-il.", 1), ("Claire le fixe.", 0)))
            .Scene.Counters!["Soupçons"].Should().Be(3, "two passages count, the third does not");
        Apply(before, Reading("Soupçons", ("ment-il. Claire le fixe.", 9))).Scene.Counters!["Soupçons"].Should().Be(1 + CharacterRegister.MaxCounterStep);
        Apply(before, Reading("Soupçons", ("Delorme hésite.", 1), ("Delorme hésite.", 1))).Scene.Counters!["Soupçons"].Should().Be(2, "a passage counts once");

        var unproven = Apply(before, Reading("Soupçons", ("Delorme avoue tout.", 1)));
        unproven.Scene.Counters!["Soupçons"].Should().Be(1);
        unproven.Rejected.Should().ContainSingle(l => l.StartsWith("Soupçons +1 rejeté : passage cité introuvable"));

        var down = Apply(before, Reading("Soupçons", ("Delorme hésite.", -1)));
        down.Scene.Counters!["Soupçons"].Should().Be(1);
        down.Rejected.Should().ContainSingle(l => l.Contains("il ne baisse jamais"));
    }

    [Fact]
    public void ARuleThatNamesACharacter_CountsForThemOnly()
    {
        // The live bench of 02/12/2026: a rule about Delorme's lies counted Hélène's and Hugo's.
        CharacterProfile[] register =
        [
            new("Paul Delorme", "", "", "", [], Aliases: ["Maître Delorme", "Delorme"]),
            new("Hugo Delorme", "", "", "", [], Aliases: ["Hugo"]),
            new("Claire Morel", "", "", "", [], Aliases: ["Maître Morel"]),
        ];
        var rule = new StoryCounter("Soupçons", 0, "+1 chaque fois que Maître Delorme ment à Claire.", OnlyUp: true);
        var outcome = CharacterRegister.Apply(
            new RegisterInput(register, new SceneState(0, "Bureau", []), SceneSettings.Default, 3, Page, [], [], [], Counters: [rule]),
            null,
            [new CounterReading("Soupçons", [new CounterMoment("Delorme hésite.", "Maître Delorme", "esquive", 1), new CounterMoment("Claire le fixe.", "Hugo", "ment", 1)])]);

        CharacterRegister.NamedInRule(register, rule.Rule).Select(c => c.Name).Should().Equal("Paul Delorme");
        outcome.Scene.Counters!["Soupçons"].Should().Be(1);
        outcome.Rejected.Should().ContainSingle(l => l.Contains("la règle vise Paul Delorme, pas Hugo"));
    }

    [Fact]
    public void ARuleAboutAnswers_CountsAPassageOnlyWithItsQuestion()
    {
        // The live bench of 02/12/2026: « Soupçons » reached 12 on sentences that answered nothing.
        const string Talk = "« Où est le testament ? » demande Claire. « Je ne sais pas », répond Delorme. « Je compte sur vous », ajoute-t-il. Il sourit.";
        var rule = new StoryCounter("Soupçons", 0, "+1 chaque fois que Delorme ment ou esquive une question de Claire.", OnlyUp: true);
        var outcome = CharacterRegister.Apply(
            new RegisterInput([], new SceneState(0, "Bureau", []), SceneSettings.Default, 3, Talk, [], [], [], Counters: [rule]),
            null,
            [new CounterReading("Soupçons", [
                new CounterMoment("« Je ne sais pas », répond Delorme.", null, "esquive", 1, Question: "« Où est le testament ? » demande Claire."),
                new CounterMoment("« Je compte sur vous », ajoute-t-il.", null, "ment", 1),
                new CounterMoment("Il sourit.", null, "ment", 1, Question: "« Qui a la clé ? »"),
            ])]);

        CharacterRegister.AboutAnswers(rule.Rule).Should().BeTrue();
        CharacterRegister.AboutAnswers("+1 quand Delorme ment").Should().BeFalse();
        outcome.Scene.Counters!["Soupçons"].Should().Be(1);
        outcome.Rejected.Should().Contain(l => l.Contains("aucune question n'est citée"))
            .And.Contain(l => l.Contains("la question citée est introuvable dans la page"));
    }

    [Fact]
    public void TheCountersAgent_WritesTheQuestionFirst()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new CounterMoment("p", "w", "r", 1, "q"));

        json.IndexOf("Question", StringComparison.Ordinal).Should().BeLessThan(json.IndexOf("Passage", StringComparison.Ordinal));
    }

    [Fact]
    public void TheTrace_TellsAJudgementFromASilence_AndGivesEachPassageCounted()
    {
        // The live bench of 01/12/2026: « Soupçons » stayed at 0 for ten pages, and nothing said why.
        var before = new SceneState(0, "Bureau", []);

        Apply(before, Reading("Soupçons")).Applied.Should().Contain("Soupçons : inchangé (aucun passage selon l'agent)");
        Apply(before, Reading("Soupçons", ("Claire le fixe.", 0))).Applied.Should().Contain("Soupçons : inchangé (1 passage examiné, aucun ne compte)");
        Apply(before).Rejected.Should().Contain("Soupçons : l'agent n'en a rien dit, inchangé");
        Apply(before, Reading("Soupçons", ("Delorme hésite.", 1))).Applied
            .Should().Contain("Soupçons +1 (esquive) — cité : « Delorme hésite. »").And.Contain("Soupçons : 0 → 1 (+1)");
    }

    [Fact]
    public void ACounter_StartsAtItsStart_WhenTheRunBeganBeforeIt_AndStaysWithoutAnswer()
    {
        Apply(new SceneState(0, "Bureau", [])).Scene.Counters.Should().Equal(new Dictionary<string, int> { ["Soupçons"] = 0 });

        var noAnswer = CharacterRegister.Apply(
            new RegisterInput([], new SceneState(0, null, [], new Dictionary<string, int> { ["Soupçons"] = 2 }), SceneSettings.Default, 3, Page, [], [], [], Counters: [Suspicion]),
            null);
        noAnswer.Scene.Counters!["Soupçons"].Should().Be(2);
    }

    [Fact]
    public void TheSceneLine_GivesTheCounters_AndAJumpKeepsThem()
    {
        var dynamics = new StoryDynamics(Counters: [Suspicion]);
        var scene = SceneState.Start(new SceneSettings(StartPlace: "Bureau"), dynamics) with { Counters = new Dictionary<string, int> { ["Soupçons"] = 2 } };

        CharacterRegister.DescribeScene(SceneSettings.Default, scene, dynamics).Should().EndWith("lieu : Bureau · Soupçons : 2");

        var jump = PagePlanner.Build("Agir", "Page.", AuthorDirective.From("Le soir.", DirectiveKind.Saut, new SceneJump(600, "Appartement")), scene, [], null);
        jump.Scene.Counters.Should().BeSameAs(scene.Counters);
    }

    [Fact]
    public void TheBible_GivesTheCountersRules_AndSaysTheCodeKeepsThem()
        => new StoryWorld("Le Cabinet Delorme", "Mystery", Dynamics: new StoryDynamics(Counters: [Suspicion])).ToPromptSection()
            .Should().Contain("Compteurs (tenus par le code, qui en donne la valeur avec la scène ; ne l'écris jamais dans la page) :")
            .And.Contain("- Soupçons — +1 quand Delorme ment (il ne baisse jamais)");

    [Fact]
    public void ACounterLineTheNarratorWritesAnyway_IsTakenOffThePage()
    {
        const string Text = "Claire le fixe.\n\n**Soupçons : 0** — en secret : Delorme va admettre…";

        NarrativeCleanup.StripCounterLines(Text, ["Soupçons"]).Should().Be("Claire le fixe.");
        NarrativeCleanup.StripCounterLines("Ses soupçons : 3 hypothèses.", ["Soupçons"]).Should().Be("Ses soupçons : 3 hypothèses.", "only a line that starts with the counter");
        NarrativeCleanup.StripCounterLines(Text, null).Should().Be(Text);
    }

    [Fact]
    public void TheDynamics_RoundTripThroughTheEditorAndTheirStoredForm()
    {
        var draft = new StoryDynamicsDraft { Pace = StoryDynamics.Slow };
        draft.Counters.Add(new CounterDraft { Name = " Soupçons ", Start = 0, Rule = " +1 quand Delorme ment ", OnlyUp = true });
        draft.Counters.Add(new CounterDraft { Name = " " });

        var dynamics = draft.ToDynamics()!;

        dynamics.Counters.Should().Equal(new StoryCounter("Soupçons", 0, "+1 quand Delorme ment", true));
        StoryDynamics.Read(dynamics.Serialize())!.Pace.Should().Be(StoryDynamics.Slow);
        StoryDynamics.Read(dynamics.Serialize())!.Counters.Should().Equal(dynamics.Counters);
        StoryDynamicsDraft.From(dynamics).Counters.Single().Name.Should().Be("Soupçons");
        StoryDynamics.Read("{pas du json").Should().BeNull();
    }
}
