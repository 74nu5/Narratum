using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The fixes drawn from the IQ3_XXS / IQ3_M comparison of 29/11/2026
/// (Docs/comparaison-iq3xxs-iq3m.html).
/// </summary>
public sealed class AgentFixesTests
{
    private const string Page =
        "Je me penche sur la carte, les lunettes cerclées de fer glissant sur mon nez. "
        + "Dans le reflet, je me vois telle que je suis : robe de soie rouge, pieds nus. Mais ce sont mes yeux qui me terrifient.";

    private static readonly CharacterProfile Ilse = new("Ilse Varn", "", "Apprentie.", "", [], FromUniverse: true, Met: true);

    private static RegisterInput Input(string page = Page)
        => new([Ilse], new SceneState(0, "La Tour", []), SceneSettings.Default, 2, page, ["pudeur"], ["haut", "accessoires"], ["La Tour", "La Halle"]);

    [Theory]
    [InlineData("Les lunettes cerclées de fer glissent sur mon nez.", true)]
    [InlineData("Dans le reflet, je me vois telle que je suis [...] Mais ce sont mes yeux qui me terrifient", true)]
    [InlineData("Les lunettes cerclées d'or tombent de mon nez.", false)]
    public void AProof_MatchesTheWordsOfThePage_ToTheirStem(string proof, bool holds)
        => CharacterRegister.ProofHolds(proof, Page).Should().Be(holds);

    [Fact]
    public void TheConsistencyAgent_IsToldWhatTheAuthorAsked()
    {
        AnalystPrompts.Consistency(["Ilse porte des bottes"], "Ilse est pieds nus.")
            .Should().StartWith("CONSIGNE DE L'AUTEUR POUR CETTE PAGE").And.Contain("Ilse est pieds nus.");
        AnalystPrompts.Consistency(["Ilse porte des bottes"]).Should().NotContain("CONSIGNE DE L'AUTEUR");
    }

    [Fact]
    public void ANoteWithASemicolon_StaysOneNote_ButTheOlderFormIsSplit()
    {
        NarratorNotes.Parse("- La pièce était scellée depuis cent ans ; la carte d'hier l'a rouverte.\n- Le Maître ment depuis le début.")
            .Select(s => s.Content).Should().Equal(
                "La pièce était scellée depuis cent ans ; la carte d'hier l'a rouverte.", "Le Maître ment depuis le début.");
        NarratorNotes.Parse(", à ne pas révéler : La pièce était scellée ; Le Maître ment depuis le début.)")
            .Should().HaveCount(2);
    }

    [Theory]
    [InlineData("Résumé de la dernière page :\n\nIlse descend au sous-sol.", "Ilse descend au sous-sol.")]
    [InlineData("**Résumé :**\nIlse descend au sous-sol.\n\n=== CONSIGNE : RÉSUMÉ DE PAGE ===", "Ilse descend au sous-sol.")]
    [InlineData("Ilse résume la situation : la porte est ouverte.", "Ilse résume la situation : la porte est ouverte.")]
    public void APageSummary_LosesWhatTheModelPutAroundIt(string raw, string clean)
        => AnalystPrompts.CleanPageSummary(raw).Should().Be(clean);

    [Fact]
    public void APageSummary_WithNothingLeft_IsNone()
        => AnalystPrompts.CleanPageSummary("Résumé de la page :\n=== CONSIGNE ===").Should().BeNull();

    [Theory]
    [InlineData("Archives profondes", "Lieu secret de la tour", false)]
    [InlineData("La Halle", "Marché couvert", false)]
    [InlineData("Structure d'ombre", "Objet", false)]
    [InlineData("Le Gardien", "Gardien du lieu", true)]
    public void APlaceOrAThing_IsNoNewcomer(string name, string role, bool accepted)
    {
        var page = $"Ilse entre. {name} est là, immense et silencieux.";
        var outcome = CharacterRegister.Apply(Input(page), new SceneReport(
            new SceneUpdate(10, "minute", null, ["Ilse Varn"]), null,
            [new Newcomer(name, role, "Une présence.", $"{name} est là, immense et silencieux.", null, null)]));

        outcome.Register.Any(c => c.Name == name).Should().Be(accepted);
        if (!accepted)
            outcome.Rejected.Should().Contain(r => r.Contains("pas un personnage"));
    }

    [Fact]
    public void APage_AlwaysTakesSomeTime()
    {
        var outcome = CharacterRegister.Apply(Input(), new SceneReport(new SceneUpdate(0, "minute", null, ["Ilse Varn"]), null, null));

        outcome.Scene.ElapsedMinutes.Should().Be(StoryClock.MinPageMinutes);
        CharacterRegister.Apply(Input(), new SceneReport(new SceneUpdate(2, "heure", null, ["Ilse Varn"], TimeProof: "Mais ce sont mes yeux qui me terrifient"), null, null))
            .Scene.ElapsedMinutes.Should().Be(120);
    }
}
