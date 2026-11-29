using FluentAssertions;
using Narratum.Orchestration.Models;
using Xunit;

namespace Narratum.Orchestration.Tests.Models;

/// <summary>
/// Roster merge (task 2.8). Seen live on 29/11/2026: asked to complete the sheets, the model
/// sometimes returned only the new page's facts (Livia: 10 facts, then 5). The merge keeps them.
/// </summary>
public sealed class StoryCharactersMergeTests
{
    private static CharacterProfile Livia(params string[] facts)
        => new("Livia Sombreverre", "Protagoniste", "Souffleuse de verre", "Prudente", facts);

    [Fact]
    public void NewFacts_AreAddedToThePreviousOnes_WithoutDuplicates()
    {
        var previous = new[] { Livia("Marche pieds nus dans la cendre", "Est payée au triple tarif") };
        var updated = new[] { Livia("Se met à courir", "marche pieds nus dans la cendre.") };

        var merged = StoryCharacters.Merge(previous, updated);

        merged.Should().ContainSingle().Which.KeyFacts.Should().Equal(
            "Marche pieds nus dans la cendre", "Est payée au triple tarif", "Se met à courir");
    }

    [Fact]
    public void ACharacterTheAgentForgot_IsKept()
    {
        var previous = new[] { Livia("Marche pieds nus"), new CharacterProfile("L'homme voûté", "Commanditaire", "Grand", "", ["Paie triple"]) };
        var updated = new[] { Livia("Court vers le lac") };

        var merged = StoryCharacters.Merge(previous, updated);

        merged.Select(c => c.Name).Should().Equal("Livia Sombreverre", "L'homme voûté");
        merged[1].KeyFacts.Should().Equal("Paie triple");
    }

    [Fact]
    public void EmptyFields_KeepTheOldValue_FilledOnesReplaceIt()
    {
        var previous = new[] { Livia("Fait") };
        var updated = new[] { new CharacterProfile("Livia Sombreverre", "", "", "S'enfuit avec la structure", []) };

        var merged = StoryCharacters.Merge(previous, updated).Single();

        merged.Role.Should().Be("Protagoniste");
        merged.Description.Should().Be("Souffleuse de verre");
        merged.Evolution.Should().Be("S'enfuit avec la structure");
    }

    [Fact]
    public void AShortName_MatchesTheFullOne_ButNotAnotherCharacter()
    {
        var previous = new[] { Livia("Marche pieds nus"), new CharacterProfile("Le Verrier", "Témoin", "Cape grise", "", ["Les a vus"]) };
        var updated = new[]
        {
            new CharacterProfile("Livia", "Protagoniste", "", "", ["Court"]),
            new CharacterProfile("Les Verriers", "Adversaires", "Gardes", "", ["Les poursuivent"]),
        };

        var merged = StoryCharacters.Merge(previous, updated);

        merged.Select(c => c.Name).Should().Equal("Livia Sombreverre", "Le Verrier", "Les Verriers");
        merged[0].KeyFacts.Should().Equal("Marche pieds nus", "Court");
    }

    [Fact]
    public void ArticlesAndQualifiers_DoNotSplitACharacter()
    {
        // Seen live on page 8: the same man came back under a second name.
        var previous = new[]
        {
            new CharacterProfile("L'homme voûté", "Commanditaire", "Grand", "", ["Paie triple"]),
            new CharacterProfile("Le Verrier", "Témoin", "Cape grise", "", ["Les a vus"]),
        };
        var updated = new[]
        {
            new CharacterProfile("Homme voûté (Commanditaire)", "Allié", "", "", ["Se rend"]),
            new CharacterProfile("Le Verrier (Témoin)", "Adversaire", "", "", ["Crie"]),
            new CharacterProfile("Les Verriers (autres)", "Adversaires", "Gardes", "", ["Approchent"]),
        };

        var merged = StoryCharacters.Merge(previous, updated);

        merged.Select(c => c.Name).Should().Equal("Homme voûté (Commanditaire)", "Le Verrier (Témoin)", "Les Verriers (autres)");
        merged[0].KeyFacts.Should().Equal("Paie triple", "Se rend");
        merged[1].KeyFacts.Should().Equal("Les a vus", "Crie");
    }

    [Fact]
    public void ADuplicateAlreadySaved_IsFoldedBackIntoOneSheet()
    {
        var previous = new[]
        {
            new CharacterProfile("L'homme voûté", "Commanditaire", "Grand", "", ["Paie triple"]),
            new CharacterProfile("Homme voûté (Commanditaire)", "Allié", "", "", ["Se rend"]),
        };

        var merged = StoryCharacters.Merge(previous, []);

        merged.Should().ContainSingle().Which.KeyFacts.Should().Equal("Paie triple", "Se rend");
    }

    [Fact]
    public void AFailedAgent_LeavesThePreviousRosterIntact()
    {
        var previous = new[] { Livia("Marche pieds nus") };

        StoryCharacters.Merge(previous, []).Should().BeEquivalentTo(previous);
    }

    [Fact]
    public void TooManyFacts_KeepTheFoundingOnesAndTheMostRecent()
    {
        var facts = Enumerable.Range(1, 30).Select(i => $"Fait {i}").ToArray();

        var merged = StoryCharacters.Merge([], [Livia(facts)]).Single();

        merged.KeyFacts.Should().HaveCount(StoryCharacters.MaxFactsPerCharacter);
        merged.KeyFacts.Take(StoryCharacters.FoundingFacts).Should().Equal("Fait 1", "Fait 2", "Fait 3", "Fait 4", "Fait 5");
        merged.KeyFacts.Last().Should().Be("Fait 30");
        merged.KeyFacts.Should().NotContain("Fait 6");
    }
}
