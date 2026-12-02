using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The fixes drawn from the four-model comparison of 29/11/2026
/// (Docs/comparaison-quatre-modeles.html).
/// </summary>
public sealed class AgentFixesRoundTwoTests
{
    private static readonly CharacterProfile Ilse = new("Ilse Varn", "", "Apprentie.", "", [], FromUniverse: true, Met: true);

    private static RegisterInput Input(string page)
        => new([Ilse], new SceneState(0, "La Tour", []), SceneSettings.Default, 2, page, ["pudeur"], ["haut"], ["La Tour"]);

    [Theory]
    [InlineData("minutes", 20, 20)]
    [InlineData("min", 20, 20)]
    [InlineData("heures", 2, 120)]
    [InlineData("h", 1, 60)]
    [InlineData("jours", 1, 1440)]
    [InlineData("parsecs", 3, StoryClock.MinPageMinutes)]
    public void TheClock_ReadsPluralAndShortUnits_AndAPageStillTakesItsTime(string unit, int amount, long expected)
        => CharacterRegister.Apply(Input("Ilse attend."), new SceneReport(new SceneUpdate(amount, unit, null, ["Ilse Varn"], TimeProof: "Ilse attend."), null, null))
            .Scene.ElapsedMinutes.Should().Be(expected);

    [Fact]
    public void ACorrection_ThatTakesAwayWhatTheAuthorAsked_IsRefused()
    {
        const string page = "Je baisse les yeux. Je porte une robe de soie rouge que je ne reconnais pas. Mes pieds sont nus.";
        const string directive = "Dans cette page, décris Ilse dans sa robe de soie rouge et pieds nus, sans jamais expliquer de changement de tenue.";

        var outcome = PageCorrector.Apply(page,
            [new Inconsistency("Je porte une robe de soie rouge que je ne reconnais pas.", "la fiche dit pull gris",
                "Je porte une robe de laine grise que je ne reconnais pas.")],
            directive);

        outcome.Text.Should().Be(page);
        outcome.Rejected.Should().ContainSingle().Which.Should().Contain("consigne de l'auteur");
    }

    [Fact]
    public void ACorrection_ThatKeepsWhatTheAuthorAsked_Passes()
    {
        const string page = "Je porte une robe de soie rouge et des bottes de cuir. Il pleut.";

        PageCorrector.Apply(page,
            [new Inconsistency("Je porte une robe de soie rouge et des bottes de cuir.", "pieds nus demandés",
                "Je porte une robe de soie rouge et rien aux pieds.")],
            "Ilse en robe de soie rouge, pieds nus.")
            .Applied.Should().ContainSingle();
    }

    [Fact]
    public void ACharacterNamedInThePage_SentAsAnUpdate_GetsASheet()
    {
        const string page = "Master Cartwright apparaît sur le palier, ses cheveux gris ébouriffés. « Ilse », dit-il.";
        var outcome = CharacterRegister.Apply(Input(page), new SceneReport(
            new SceneUpdate(5, "minute", null, ["Ilse Varn"]),
            [
                new CharacterUpdate("Master Cartwright", "Il a peur.", ["Il dessine en dormant"], null, null, null, null),
                new CharacterUpdate("Hargrove", null, null, null, null, null, null),
            ],
            null));

        var cartwright = outcome.Register.Single(c => c.Name == "Master Cartwright");
        cartwright.Met.Should().BeTrue();
        cartwright.Summary.Should().Be("Il a peur.");
        cartwright.KeyFacts.Should().Contain("Il dessine en dormant");
        outcome.Applied.Should().Contain("Master Cartwright · nouveau personnage (nommé dans la page)");
        outcome.Rejected.Should().Contain("Hargrove · rejeté : aucune fiche à ce nom", "he is not in the page");
    }

    [Theory]
    [InlineData("Les sept cartographes")]
    [InlineData("Deux gardes")]
    [InlineData("3 apprentis")]
    public void AGroup_IsNoNewcomer(string name)
    {
        var page = $"{name} entrent dans l'atelier.";
        var outcome = CharacterRegister.Apply(Input(page), new SceneReport(
            new SceneUpdate(5, "minute", null, ["Ilse Varn"]), null,
            [new Newcomer(name, "Collègues", "Ils arrivent.", page, null, null)]));

        outcome.Register.Should().NotContain(c => c.Name == name);
    }

    [Theory]
    [InlineData(Narration.FirstPerson, "première personne")]
    [InlineData(Narration.SecondPerson, "deuxième personne")]
    [InlineData(Narration.ThirdPerson, "troisième personne")]
    public void TheChoices_AreWrittenInThePersonOfTheStory(string person, string expected)
    {
        AnalystPrompts.Choices("Ilse Varn", person).Should().Contain(expected);
        AnalystPrompts.Choices(null, person).Should().NotContain("personne, comme le récit");
    }
}
