using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// Sheets that do not lie (P5 of the prompt audit: C7, C8, C9). Seen in the test of 30/11/2026: a
/// guessed chignon imposed on a woman the page described with short hair, « récemment » still telling
/// page 3 at page 5, and an organisation dressed like a person.
/// </summary>
public sealed class TruthfulSheetsTests
{
    private static readonly CharacterProfile Claire = new(
        "Claire Morel", "", "", "Elle soupçonne Hugo.", ["Ancien fait"], Met: true,
        Appearance: new Dictionary<string, string> { ["haut"] = "chemisier blanc", ["cheveux"] = "chignon brun" },
        History:
        [
            new RegisterChange(1, "apparence", "cheveux", null, "chignon brun", CharacterRegister.Inferred),
            new RegisterChange(2, "fait", "fait", null, "Elle a lu le testament"),
            new RegisterChange(3, "évolution", "évolution", null, "Elle soupçonne Hugo."),
            new RegisterChange(4, "fait", "fait", null, "Elle a vu l'étagère vide"),
            new RegisterChange(5, "fait", "fait", null, "Elle a parlé à sa mère"),
        ]);

    [Fact]
    public void AGuessedValue_IsMarked_ForTheNarrator_AndIsNoFactForTheConsistencyAgent()
    {
        CharacterRegister.DescribeForNarrator([Claire], 5).Should().Contain("haut = chemisier blanc ; cheveux = chignon brun (supposé)");
        CharacterRegister.AppearanceFacts([Claire]).Should().Equal("Au début de la page, Claire Morel porte : haut = chemisier blanc");
    }

    [Fact]
    public void AGuessedValue_ThatAPageShowedSince_IsNoLongerAGuess()
    {
        var shown = Claire with { History = [.. Claire.History!, new RegisterChange(4, "apparence", "cheveux", "chignon brun", "chignon brun", Proof: "Son chignon se défait.")] };

        CharacterRegister.IsGuessed(shown, "cheveux").Should().BeFalse();
        CharacterRegister.IsGuessed(Claire, "cheveux").Should().BeTrue();
        CharacterRegister.IsGuessed(Claire, "haut").Should().BeFalse("the author's sheet is no guess");
    }

    [Fact]
    public void TheNarrator_IsGivenOnlyRecentFacts_Dated_AndARecentEvolution()
    {
        var text = CharacterRegister.DescribeForNarrator([Claire], 5);

        text.Should().Contain("ces dernières pages : p. 4 : Elle a vu l'étagère vide ; p. 5 : Elle a parlé à sa mère")
            .And.NotContain("Elle a lu le testament")
            .And.NotContain("où il en est", "the evolution dates from page 3");
        CharacterRegister.DescribeForNarrator([Claire], 4).Should().Contain("où il en est : Elle soupçonne Hugo.");
    }

    [Theory]
    [InlineData("Fondation Morel", "Organisme financier créé par Antoine")]
    [InlineData("Société Vasseur", null)]
    [InlineData("La Banque Rhône", "Créancier")]
    public void AnEntity_IsNoCharacter(string name, string? role)
    {
        var input = new RegisterInput([], new SceneState(0, "Bureau", []), SceneSettings.Default, 3, $"Claire relit le dossier de la {name}.", [], [], ["Bureau"]);

        var outcome = CharacterRegister.Apply(input, new SceneReport(null, [], [new Newcomer(name, role, null, $"le dossier de la {name}", null, null)]));

        outcome.Register.Should().BeEmpty();
        outcome.Rejected.Should().ContainSingle(l => l.Contains("pas un personnage"));
    }

    [Fact]
    public void TheBible_GivesAUsualPlace_NotWhereSomeoneIsNow()
        => new StoryWorld("Le Cabinet", "Mystery", Characters: [new WorldCharacter("Inès Barre", Place: "Accueil du cabinet")])
            .ToPromptSection().Should().Contain("(lieu habituel : Accueil du cabinet)").And.NotContain("se trouve");
}
