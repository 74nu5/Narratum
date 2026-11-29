using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Narratum.Core;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// Promoting a character a run invented into the universe's cast — the way canon born mid-story
/// survives the story that invented it.
/// </summary>
public sealed class UniverseServiceTests
{
    private const string UniverseId = "univers-1";

    private readonly Mock<IUniverseRepository> _repository = new();
    private readonly UniverseService _service;

    public UniverseServiceTests()
        => _service = new UniverseService(_repository.Object, NullLogger<UniverseService>.Instance);

    private void GivenUniverseWithCast(string serializedCharacters)
        => _repository
            .Setup(r => r.GetAsync(UniverseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Universe(
                UniverseId, "Le Pont des Verriers", "Fantasy", null, null,
                serializedCharacters, "[]", null, null, DateTime.UtcNow));

    [Fact]
    public async Task AddCharacterAsync_AppendsToTheCast_KeepingWhoWasAlreadyThere()
    {
        GivenUniverseWithCast("""[{"Name":"Livia","Description":"Souffleuse"}]""");

        Universe? saved = null;
        _repository
            .Setup(r => r.UpdateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()))
            .Callback<Universe, CancellationToken>((u, _) => saved = u)
            .Returns(Task.CompletedTask);

        var added = await _service.AddCharacterAsync(UniverseId, new WorldCharacter("Maître Orvane", "Doyen"));

        added.Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.SerializedCharacters.Should().Contain("Livia").And.Contain("Orvane");
    }

    [Theory]
    [InlineData("Maître Orvane")]
    [InlineData("maître orvane")]
    public async Task AddCharacterAsync_IsIdempotent_WhenTheCastAlreadyKnowsTheName(string name)
    {
        // Clicking twice must not duplicate the character.
        GivenUniverseWithCast("""[{"Name":"Maître Orvane","Description":"Doyen"}]""");

        var added = await _service.AddCharacterAsync(UniverseId, new WorldCharacter(name, "Doyen"));

        added.Should().BeFalse();
        _repository.Verify(r => r.UpdateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddCharacterAsync_RefusesANamelessCharacter()
    {
        var added = await _service.AddCharacterAsync(UniverseId, new WorldCharacter("  ", "Sans nom"));

        added.Should().BeFalse();
        _repository.Verify(r => r.UpdateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddCharacterAsync_ReturnsFalse_WhenTheUniverseIsGone()
    {
        _repository
            .Setup(r => r.GetAsync(UniverseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Universe?)null);

        (await _service.AddCharacterAsync(UniverseId, new WorldCharacter("Orvane"))).Should().BeFalse();
    }

    // ---------- Prologue, objective and narrator rules (lot 1) ----------

    [Fact]
    public async Task CreateAsync_KeepsThePrologueTheObjectiveAndTheRules()
    {
        Universe? created = null;
        _repository
            .Setup(r => r.CreateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()))
            .Callback<Universe, CancellationToken>((u, _) => created = u)
            .ReturnsAsync((Universe u, CancellationToken _) => u);

        var info = await _service.CreateAsync(
            "Le Pont des Verriers", "Fantasy", "Une cité de verre", null, [], [], null, null,
            prologue: "Depuis cinq ans, le maître a disparu.",
            objective: "Retrouver le maître.",
            narratorRules: "Crier fissure le verre.");

        created!.Prologue.Should().Be("Depuis cinq ans, le maître a disparu.");
        created.Objective.Should().Be("Retrouver le maître.");
        created.NarratorRules.Should().Be("Crier fissure le verre.");
        info.ToWorld().Should().BeEquivalentTo(new
        {
            Prologue = "Depuis cinq ans, le maître a disparu.",
            Objective = "Retrouver le maître.",
            NarratorRules = "Crier fissure le verre.",
        });
    }

    [Fact]
    public async Task UpdateAsync_KeepsThePrologueTheObjectiveAndTheRules()
    {
        Universe? saved = null;
        _repository
            .Setup(r => r.UpdateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()))
            .Callback<Universe, CancellationToken>((u, _) => saved = u)
            .Returns(Task.CompletedTask);

        await _service.UpdateAsync(new UniverseInfo(
            UniverseId, "Le Pont des Verriers", "Fantasy", null, null, [], [], null, null, DateTime.UtcNow,
            Prologue: "P", Objective: "O", NarratorRules: "R"));

        saved!.Prologue.Should().Be("P");
        saved.Objective.Should().Be("O");
        saved.NarratorRules.Should().Be("R");
    }

    [Fact]
    public void TheBible_GivesTheRulesTheObjectiveAndThePrologue_ToEveryPrompt()
    {
        var world = new StoryWorld(
            "Le Pont des Verriers", "Fantasy", "Une cité de verre", "Phrases courtes",
            Prologue: "Depuis cinq ans, le maître a disparu.",
            Objective: "Retrouver le maître.",
            NarratorRules: "Crier fissure le verre.");

        var section = world.ToPromptSection();

        section.Should().Contain("Règles du monde et consignes, à respecter impérativement :\nCrier fissure le verre.")
            .And.Contain("Objectif de l'histoire (le récit y tend, sans l'atteindre trop vite) : Retrouver le maître.")
            .And.Contain("Prologue (ce qui précède la page 1, déjà connu du lecteur) :\nDepuis cinq ans, le maître a disparu.");
        world.ToFacts().Should().Contain("Règles du monde : Crier fissure le verre.");
    }

    [Fact]
    public void TheBible_WithoutTheNewFields_IsUnchanged()
        => new StoryWorld("Monde", "Fantasy", "Décor").ToPromptSection()
            .Should().Be("Monde : Monde (Fantasy)\nDécor");

    [Fact]
    public void TheChoiceAgent_IsToldToHeadForTheObjective()
        => AnalystPrompts.Choices().Should().Contain("objectif");

    // ---------- Character sheets and the universe's lists (lot 2) ----------

    [Fact]
    public async Task CreateAndUpdate_KeepTheUniversesLists_AndFullSheets()
    {
        Universe? created = null;
        _repository
            .Setup(r => r.CreateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()))
            .Callback<Universe, CancellationToken>((u, _) => created = u)
            .ReturnsAsync((Universe u, CancellationToken _) => u);
        var ilse = new WorldCharacter("Ilse", Playable: true, Personality: new Dictionary<string, int> { ["pudeur"] = 90 });

        var info = await _service.CreateAsync(
            "La Tour", "Fantasy", null, null, [ilse], [], null, null,
            appearanceFields: ["haut", "bas"], personalityTraits: ["pudeur"]);

        info.AppearanceFields.Should().Equal("haut", "bas");
        info.PersonalityTraits.Should().Equal("pudeur");
        info.Characters.Single().Should().BeEquivalentTo(ilse);

        Universe? saved = null;
        _repository
            .Setup(r => r.UpdateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()))
            .Callback<Universe, CancellationToken>((u, _) => saved = u)
            .Returns(Task.CompletedTask);
        await _service.UpdateAsync(info with { PersonalityTraits = ["volonté"] });

        System.Text.Json.JsonSerializer.Deserialize<List<string>>(saved!.SerializedPersonalityTraits!).Should().Equal("volonté");
        created!.SerializedAppearanceFields.Should().Be("""["haut","bas"]""");
    }

    [Fact]
    public async Task TheNarrationPerson_IsKept_AndAnUnknownOneBecomesTheThird()
    {
        Universe? created = null;
        _repository
            .Setup(r => r.CreateAsync(It.IsAny<Universe>(), It.IsAny<CancellationToken>()))
            .Callback<Universe, CancellationToken>((u, _) => created = u)
            .ReturnsAsync((Universe u, CancellationToken _) => u);

        var info = await _service.CreateAsync("La Tour", "Fantasy", null, null, [], [], null, null, narrationPerson: "tu");
        info.NarrationPerson.Should().Be("tu");
        info.ToWorld().NarrationPerson.Should().Be("tu");

        await _service.CreateAsync("La Tour", "Fantasy", null, null, [], [], null, null, narrationPerson: "vous");
        created!.NarrationPerson.Should().Be("il");
    }

    [Fact]
    public async Task AUniverseWithoutLists_UsesTheDefaults()
    {
        GivenUniverseWithCast("[]");

        var info = await _service.GetAsync(UniverseId);

        info!.AppearanceFields.Should().BeNull();
        CharacterSheet.OrDefault(info.AppearanceFields, CharacterSheet.DefaultAppearanceFields)
            .Should().Equal(CharacterSheet.DefaultAppearanceFields);
    }
}
