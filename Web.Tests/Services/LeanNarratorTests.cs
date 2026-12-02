using FluentAssertions;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Narratum.Web.Services.Prompting;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// A leaner narrator (P2 of the prompt audit: C4, C11, C14, C24). Seen on 30/11/2026: « Genre :
/// Fantasy » heading the prompt of a mystery, the genre in English in the bible, two identities and
/// the language order twice, and the run's technical page 0 summarised as a page of the story.
/// </summary>
public sealed class LeanNarratorTests
{
    private static IReadOnlyList<Microsoft.Extensions.AI.ChatMessage> Narrator(string kind = "") => PromptTemplates.Messages("narrateur/page", new()
    {
        ["monde"] = "Le Cabinet Delorme",
        ["bible"] = new StoryWorld("Le Cabinet Delorme", "Mystery", "Lyon.").ToPromptSection(),
        ["memoire"] = "PAGES RÉCENTES : …",
        ["action"] = "Agir",
        ["consigne"] = kind.Length == 0 ? string.Empty : "Le soir même.",
        ["typeConsigne"] = kind,
        ["consigneNotes"] = NarratorNotes.Instruction,
        ["rappelNotes"] = NarratorNotes.Reminder,
        ["francais"] = AnalystPrompts.FrenchOnly,
    });

    [Fact]
    public void TheHeader_NoLongerSaysFantasy_AndTheBibleGivesTheGenreInFrench()
    {
        var user = Narrator()[1].Text;

        user.Should().NotContain("Genre : Fantasy").And.NotContain("Atmosphérique et prenant");
        user.Should().Contain("Monde : Le Cabinet Delorme (mystère)").And.NotContain("Mystery");
        Genres.Label("SciFi").Should().Be("Science-Fiction");
        Genres.Label("Stargate").Should().Be("Stargate", "a genre typed by hand stays as written");
    }

    [Fact]
    public void OneIdentity_AndTheLanguageOrderOnce_AtTheEnd()
    {
        var messages = Narrator();
        var all = messages[0].Text + messages[1].Text;

        System.Text.RegularExpressions.Regex.Matches(all, "Tu es un maître conteur").Count.Should().Be(1);
        System.Text.RegularExpressions.Regex.Matches(all, System.Text.RegularExpressions.Regex.Escape(AnalystPrompts.FrenchOnly)).Count.Should().Be(1);
        messages[0].Text.Should().NotContain(AnalystPrompts.FrenchOnly);
    }

    [Theory]
    [InlineData("", "LONGUEUR : une page de 300 à 450 mots")]
    [InlineData("saut", "LONGUEUR : une page de 250 à 350 mots")]
    public void TheLength_FollowsThePage_AndComesLast(string kind, string length)
    {
        var user = Narrator(kind)[1].Text;

        user.Should().Contain(length);
        user.IndexOf("LONGUEUR", StringComparison.Ordinal).Should().BeGreaterThan(user.IndexOf("EN CAS DE CONFLIT", StringComparison.Ordinal));
    }

    [Fact]
    public void ARunWithOnlyItsPageZero_HasNoMemoryYet()
    {
        StoryMemoryView.LatestOnly(0, "Histoire créée: Le Cabinet Delorme").Pages.Should().BeEmpty();
        StoryMemoryView.LatestOnly(1, "Page 1.").Pages.Should().ContainSingle();
    }
}
