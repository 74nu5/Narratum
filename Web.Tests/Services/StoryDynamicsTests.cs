using FluentAssertions;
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
