using System.Text.Json;
using FluentAssertions;
using Narratum.Web.Models;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The enriched character sheet of lot 2: the sheet itself, its editing draft, and the universe's
/// two lists (appearance fields, personality traits).
/// </summary>
public sealed class CharacterSheetTests
{
    private static readonly IReadOnlyList<string> Traits = ["pudeur", "volonté", "loyauté"];
    private static readonly IReadOnlyList<string> Fields = ["haut", "bas", "tatouages"];

    [Fact]
    public void ADraft_BecomesTheSheet_TrimmedAndChecked()
    {
        var draft = new CharacterDraft
        {
            Name = "  Ilse Varn ",
            Playable = true,
            Aliases = "l'apprentie, Ilse Varn ; la Myope, l'apprentie",
            Summary = " Apprentie cartographe ",
            Description = "Myope, gants de laine.",
            Place = "La Tour",
            PlaceDetail = "au septième étage",
            Secret = "Elle dessine en dormant.",
        };
        draft.EnsureKeys(Traits, Fields);
        draft.Personality["pudeur"] = "150";
        draft.Personality["volonté"] = " 75 ";
        draft.Personality["loyauté"] = "beaucoup";
        draft.Personality["hors liste"] = "40";
        draft.Appearance["haut"] = " pull de laine gris ";
        draft.Appearance["tatouages"] = "   ";

        var sheet = draft.ToCharacter(Traits, Fields);

        sheet.Name.Should().Be("Ilse Varn");
        sheet.Playable.Should().BeTrue();
        sheet.Aliases.Should().Equal(["l'apprentie", "la Myope"], "the name itself and repeats are dropped");
        sheet.Summary.Should().Be("Apprentie cartographe");
        sheet.Place.Should().Be("La Tour");
        sheet.PlaceDetail.Should().Be("au septième étage");
        sheet.Secret.Should().Be("Elle dessine en dormant.");
        sheet.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["pudeur"] = 100, ["volonté"] = 75 },
            "a score is clamped to 0–100, a word is not a score, and a trait out of the list is dropped");
        sheet.Appearance.Should().BeEquivalentTo(new Dictionary<string, string> { ["haut"] = "pull de laine gris" },
            "a blank field is left to the agent to infer");
    }

    [Fact]
    public void ASheet_RoundTripsThroughItsDraft()
    {
        var sheet = new WorldCharacter(
            "Ilse Varn", "Myope.", Playable: true, Aliases: ["l'apprentie"], Summary: "Apprentie.",
            Place: "La Tour", PlaceDetail: "la nuit", Secret: "Elle dessine en dormant.",
            Personality: new Dictionary<string, int> { ["pudeur"] = 90 },
            Appearance: new Dictionary<string, string> { ["haut"] = "pull gris" });

        var draft = CharacterDraft.From(sheet);
        draft.EnsureKeys(Traits, Fields);

        draft.ToCharacter(Traits, Fields).Should().BeEquivalentTo(sheet);
    }

    [Fact]
    public void ASheetSavedBeforeLot2_StillReads()
    {
        var sheets = JsonSerializer.Deserialize<List<WorldCharacter>>("""[{"Name":"Livia","Description":"Souffleuse"}]""");

        var livia = sheets!.Single();
        livia.Should().BeEquivalentTo(new WorldCharacter("Livia", "Souffleuse"));
        livia.Playable.Should().BeFalse();
    }

    [Fact]
    public void Lists_AreParsedFromText_AndFallBackOnTheDefaults()
    {
        CharacterSheet.ParseList("haut, bas\nchaussures ; Haut,  ").Should().Equal("haut", "bas", "chaussures");

        new CharacterSheetListsDraft { AppearanceText = "  ", TraitsText = "volonté, pudeur" }
            .Should().BeEquivalentTo(new
            {
                AppearanceFields = CharacterSheet.DefaultAppearanceFields,
                PersonalityTraits = new[] { "volonté", "pudeur" },
            });
        CharacterSheet.DefaultAppearanceFields.Should().HaveCount(12);
        CharacterSheet.DefaultPersonalityTraits.Should().HaveCount(18);
    }

    [Fact]
    public void TheBible_SaysWhereToFindACharacter()
        => new StoryWorld("La Tour", "Fantasy", Characters: [new WorldCharacter("Le Maître", Summary: "Il dirige.", Place: "La Tour", PlaceDetail: "au sommet, la nuit")])
            .ToPromptSection().Should().Contain("- Le Maître — Il dirige. (lieu habituel : La Tour, au sommet, la nuit)");

    [Fact]
    public void TheBible_GivesNamesOtherNamesSummaryAndDescription_ButNotTheSecret()
    {
        var world = new StoryWorld("La Tour", "Fantasy", Characters:
        [
            new WorldCharacter("Ilse Varn", "Myope.", Playable: true, Aliases: ["l'apprentie"],
                Summary: "Apprentie cartographe", Secret: "Elle dessine en dormant."),
            new WorldCharacter("Le Maître", Summary: "Il dirige la tour."),
        ]);

        var section = world.ToPromptSection();

        section.Should().Contain("- Ilse Varn (aussi appelé : l'apprentie) — Apprentie cartographe. Myope.")
            .And.Contain("- Le Maître — Il dirige la tour.")
            .And.NotContain("dessine en dormant", "a character's secret reaches the narrator with lot 5, as hidden context");
        world.ToFacts().Should().Contain("Ilse Varn : Apprentie cartographe. Myope.");
    }
}
