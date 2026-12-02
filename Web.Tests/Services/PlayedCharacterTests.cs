using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>The played character and the point of view (lot 4).</summary>
public sealed class PlayedCharacterTests
{
    [Theory]
    [InlineData("je", "raconte à la première personne : « je » est Ilse")]
    [InlineData("tu", "raconte à la deuxième personne : « tu » est Ilse, et c'est au joueur que tu t'adresses")]
    [InlineData("il", "raconte à la troisième personne, au plus près de Ilse")]
    [InlineData(null, "raconte à la troisième personne, au plus près de Ilse")]
    [InlineData("vous", "raconte à la troisième personne, au plus près de Ilse")]
    public void PointOfView_FollowsTheUniversesPerson(string? person, string expected)
        => Narration.PointOfView("Ilse", person).Should().StartWith("Point de vue : le joueur incarne Ilse ; " + expected)
            .And.Contain("hors de sa présence");

    [Fact]
    public void WithoutAPlayedCharacter_ThereIsNoPointOfView_AndTheBibleIsUnchanged()
    {
        Narration.PointOfView(null, "je").Should().BeNull();
        new StoryWorld("Monde", "Fantasy", "Décor", NarrationPerson: "je").ToPromptSection().Should().Be("Monde : Monde (fantasy)\nDécor");
    }

    [Fact]
    public void TheBible_SaysWhoIsPlayed_SoEveryAgentKnowsWhoIsJe()
        => new StoryWorld("La Tour", "Fantasy", NarrativeStyle: "Phrases courtes.", NarrationPerson: "je", PlayedCharacter: "Ilse Varn")
            .ToPromptSection().Should().Contain("Style narratif à tenir : Phrases courtes.\nPoint de vue : le joueur incarne Ilse Varn ; raconte à la première personne");

    [Fact]
    public void TheChoices_AreThePlayedCharactersActions()
    {
        AnalystPrompts.Choices("Ilse").Should().StartWith("Le joueur incarne Ilse : chaque suite est une action de Ilse.\n");
        AnalystPrompts.Choices().Should().StartWith("Propose EXACTEMENT 3 suites");
    }

    [Fact]
    public void TheUniverse_OffersItsPlayableCharacters()
        => new UniverseInfo("u", "La Tour", "Fantasy", null, null,
                [new WorldCharacter("Ilse", Playable: true), new WorldCharacter("Le Maître"), new WorldCharacter(" ", Playable: true)],
                [], null, null, DateTime.UtcNow)
            .Playable.Select(c => c.Name).Should().Equal("Ilse");

    // ---------- The register ----------

    private static readonly CharacterProfile Ilse = new("Ilse Varn", "", "", "", [], FromUniverse: true, Playable: true);
    private static readonly CharacterProfile Master = new("Le Maître", "", "", "", [], FromUniverse: true, Met: true);

    [Fact]
    public void ThePlayedCharacter_IsInEveryPage_EvenWhenThePageSaysJe()
    {
        var input = new RegisterInput(
            [Ilse, Master], new SceneState(0, "La Tour", []), SceneSettings.Default, 1,
            "Je pousse la porte. La pièce est vide.", ["pudeur"], ["haut"], [], PlayedCharacter: "Ilse Varn");

        var outcome = CharacterRegister.Apply(input, new SceneReport(new SceneUpdate(0, null, null, []),
            [new CharacterUpdate("Ilse Varn", "Elle ose entrer.", null, null, null, null, null)], null));

        outcome.Scene.Present.Should().Equal("Ilse Varn");
        outcome.Register[0].Should().BeEquivalentTo(new { Met = true, Evolution = "Elle ose entrer." });
        outcome.Rejected.Should().BeEmpty("an update for the played character is never « absent de la page »");
    }

    [Fact]
    public void TheNarrator_AlwaysSeesThePlayedCharacter()
        => CharacterRegister.ForNarrator([Ilse, Master], new SceneState(), "Je regarde autour de moi.", "Ilse Varn")
            .Select(c => c.Name).Should().Equal("Ilse Varn");
}
