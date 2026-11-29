using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The run's register and scene (lots 3 and 7): the agent proposes, the code checks and applies.
/// </summary>
public sealed class CharacterRegisterTests
{
    private static readonly IReadOnlyList<string> Traits = ["pudeur", "volonté", "loyauté"];
    private static readonly IReadOnlyList<string> Fields = ["haut", "bas", "chaussures"];

    private const string Page =
        "Ilse enfile un pull de laine gris. Elle rougit quand le Maître la regarde. « Tu es en retard », dit-il. "
        + "Dans l'escalier, un Homme aux bandages attend en silence. Trois semaines plus tard, la tour a changé.";

    private static readonly CharacterProfile Ilse = new(
        "Ilse Varn", "", "Apprentie.", "", ["Elle est myope"], Aliases: ["l'apprentie"], Summary: "Apprentie cartographe",
        FromUniverse: true, Met: true,
        Appearance: new Dictionary<string, string> { ["haut"] = "chemisier blanc" },
        Personality: new Dictionary<string, int> { ["pudeur"] = 80 });

    private static readonly CharacterProfile Master = new("Le Maître cartographe", "", "", "", [], FromUniverse: true);

    private static readonly CharacterProfile Absent = new("Orvane", "", "", "", [], FromUniverse: true, Met: true);

    private static RegisterInput Input(params CharacterProfile[] register)
        => new(register, new SceneState(0, "La Tour", []), SceneSettings.Default, 4, Page, Traits, Fields, ["La Tour", "La Halle aux Cendres"]);

    private static SceneReport Report(
        IReadOnlyList<CharacterUpdate>? updates = null, IReadOnlyList<Newcomer>? newcomers = null, SceneUpdate? scene = null)
        => new(scene ?? new SceneUpdate(0, "minute", null, ["Ilse Varn"]), updates, newcomers);

    private static CharacterUpdate Update(
        string name,
        IReadOnlyList<string>? facts = null,
        IReadOnlyList<string>? aliases = null,
        IReadOnlyList<AppearanceChange>? appearance = null,
        IReadOnlyList<TraitShift>? shifts = null,
        IReadOnlyList<TraitScore>? initial = null,
        string? evolution = null)
        => new(name, evolution, facts, aliases, appearance, shifts, initial);

    // ---------- Seeding and reconciling ----------

    [Fact]
    public void Seed_CopiesTheUniversesSheets_NobodyMetYet()
    {
        var register = CharacterRegister.Seed(
        [
            new WorldCharacter("Ilse Varn", "Myope.", Playable: true, Aliases: ["l'apprentie"], Summary: "Apprentie.", Secret: "Elle dessine en dormant.",
                Place: "La Tour", Personality: new Dictionary<string, int> { ["pudeur"] = 90 }),
            new WorldCharacter("  "),
        ]);

        var ilse = register.Single();
        ilse.Should().BeEquivalentTo(new
        {
            Name = "Ilse Varn",
            Description = "Myope.",
            Playable = true,
            FromUniverse = true,
            Met = false,
            Summary = "Apprentie.",
            Secret = "Elle dessine en dormant.",
            Place = "La Tour",
        });
        ilse.Personality.Should().ContainKey("pudeur").WhoseValue.Should().Be(90);
    }

    [Fact]
    public void Reconcile_CompletesAnOldRoster_WithoutOverwritingWhatTheRunRecorded()
    {
        var oldRoster = new List<CharacterProfile> { new("Ilse", "Protagoniste", "Vue en page 3", "Elle doute", ["Fait du run"]) };

        var register = CharacterRegister.Reconcile(oldRoster,
        [
            new WorldCharacter("Ilse Varn", "Myope.", Aliases: ["l'apprentie"], Summary: "Apprentie.", Secret: "Le secret."),
            new WorldCharacter("Le Maître"),
        ]);

        register.Should().HaveCount(2);
        register[0].Should().BeEquivalentTo(new
        {
            Name = "Ilse",
            Role = "Protagoniste",
            Evolution = "Elle doute",
            KeyFacts = new[] { "Fait du run" },
            Summary = "Apprentie.",
            Secret = "Le secret.",
            FromUniverse = true,
        });
        register[1].Name.Should().Be("Le Maître");
    }

    // ---------- Proofs and presence ----------

    [Theory]
    [InlineData("Elle rougit quand le Maître la regarde.", true)]
    [InlineData("elle   ROUGIT quand le maître", true)]
    [InlineData("\"Tu es en retard\", dit-il", true)]
    [InlineData("Ilse enfile un pull … de laine gris", true)]
    [InlineData("Elle pleure quand le Maître la regarde.", false)]
    [InlineData("Elle", false)]
    [InlineData(null, false)]
    public void ProofHolds_OnlyForAPassageOfThePage(string? proof, bool holds)
        => CharacterRegister.ProofHolds(proof, Page).Should().Be(holds);

    [Fact]
    public void InScene_FindsTheCharactersThePageNames_ByNameFirstNameOrOtherName()
        => CharacterRegister.InScene([Ilse, Master, Absent], Page).Select(c => c.Name)
            .Should().Equal("Ilse Varn", "Le Maître cartographe");

    // ---------- Updates ----------

    [Fact]
    public void ATraitShift_IsBounded_AndNeedsItsPassage()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(
        [
            Update("Ilse", shifts:
            [
                new TraitShift("pudeur", -12, "Elle se dévoile", "Ilse enfile un pull de laine gris."),
                new TraitShift("volonté", 3, "Elle tient tête", "Elle crie sur le Maître."),
                new TraitShift("loyauté", 2, "Elle obéit", "Elle rougit quand le Maître la regarde."),
                new TraitShift("orgueil", 4, "Fière", "Elle rougit quand le Maître la regarde."),
            ]),
        ]));

        var ilse = outcome.Register.Single();
        ilse.Personality!["pudeur"].Should().Be(75, "a shift is bounded to 5 points a page");
        ilse.Personality.Should().NotContainKey("volonté", "a shift needs a score to start from");
        ilse.Personality.Should().NotContainKey("loyauté");
        outcome.Applied.Should().ContainSingle(l => l.Contains("pudeur 80 → 75") && l.Contains("borné depuis -12"));
        outcome.Rejected.Should().HaveCount(3);
        outcome.Rejected.Should().Contain(l => l.Contains("orgueil") && l.Contains("hors de la liste"));
        ilse.History.Should().ContainSingle(h => h.Kind == "trait" && h.Key == "pudeur" && h.Before == "80" && h.After == "75");
    }

    [Fact]
    public void AnAppearanceChange_NeedsItsPassage_ButAFirstValueDoesNot()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(
        [
            Update("Ilse Varn", appearance:
            [
                new AppearanceChange("haut", "pull de laine gris", "Ilse enfile un pull de laine gris."),
                new AppearanceChange("bas", "jupe plissée", null),
                new AppearanceChange("Chaussures", "bottes", "Elle chausse ses bottes."),
                new AppearanceChange("chapeau", "béret", "Ilse enfile un pull de laine gris."),
            ]),
        ]));

        var appearance = outcome.Register.Single().Appearance!;
        appearance["haut"].Should().Be("pull de laine gris");
        appearance["bas"].Should().Be("jupe plissée", "a field with no value yet takes its first one without proof");
        appearance["chaussures"].Should().Be("bottes", "a first value needs no proof either, and the field name is matched loosely");
        appearance.Should().NotContainKey("chapeau");
        outcome.Rejected.Should().ContainSingle(l => l.Contains("chapeau"));
    }

    [Fact]
    public void AnUnchangedValueReportedAgain_IsNotAChange_ButGlovesTakenOffAre()
    {
        var gloved = Ilse with { Appearance = new Dictionary<string, string> { ["haut"] = "Chemisier blanc.", ["chaussures"] = "gants de laine" } };
        var outcome = CharacterRegister.Apply(Input(gloved), Report(
        [
            Update("Ilse Varn", appearance:
            [
                new AppearanceChange("haut", "chemisier blanc", "Ilse enfile un pull de laine gris."),
                new AppearanceChange("chaussures", "gants de laine retirés", "Ilse enfile un pull de laine gris."),
            ]),
        ]));

        var ilse = outcome.Register.Single();
        ilse.Appearance!["haut"].Should().Be("Chemisier blanc.", "the same value, case and punctuation aside, changes nothing");
        ilse.Appearance["chaussures"].Should().Be("gants de laine retirés");
        ilse.History.Should().ContainSingle(h => h.Kind == "apparence");
    }

    [Fact]
    public void Facts_AreCappedAtThreeAPage_AndNeverRepeated()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(
            [Update("Ilse Varn", facts: ["Elle est myope.", "A", "B", "C", "D"], evolution: "Elle ose davantage.")]));

        var ilse = outcome.Register.Single();
        ilse.KeyFacts.Should().Equal("Elle est myope", "A", "B", "C");
        ilse.Evolution.Should().Be("Elle ose davantage.");
    }

    [Fact]
    public void AnOtherName_MustBeUsedByThePage_AndNotAlreadyDesignateSomeone()
    {
        var outcome = CharacterRegister.Apply(Input(Master), Report(
            [Update("Le Maître cartographe", aliases: ["le Maître", "Homme aux bandages", "le Doyen"])],
            scene: new SceneUpdate(0, null, null, ["Le Maître cartographe"])));

        outcome.Register.Single().Aliases.Should().Equal(["Homme aux bandages"], "« le Maître » already designates him");
        outcome.Rejected.Should().ContainSingle(l => l.Contains("le Doyen"));
    }

    [Fact]
    public void AnUpdateForACharacterAbsentFromThePage_IsRejected()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse, Absent), Report([Update("Orvane", facts: ["Il revient"])]));

        outcome.Register.Single(c => c.Name == "Orvane").KeyFacts.Should().BeEmpty();
        outcome.Rejected.Should().ContainSingle(l => l.StartsWith("Orvane") && l.Contains("absent de la page"));
    }

    [Fact]
    public void AFirstAppearance_TakesStartingScoresAndAppearance_AndMarksTheCharacterMet()
    {
        var outcome = CharacterRegister.Apply(Input(Master), Report(
            [Update("Le Maître cartographe", initial: [new TraitScore("volonté", 140), new TraitScore("pudeur", 30)],
                appearance: [new AppearanceChange("haut", "manteau de verre", null)])],
            scene: new SceneUpdate(0, null, null, ["Le Maître cartographe"])));

        var master = outcome.Register.Single();
        master.Met.Should().BeTrue();
        master.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["volonté"] = 100, ["pudeur"] = 30 });
        master.Appearance!["haut"].Should().Be("manteau de verre");
    }

    // ---------- Newcomers ----------

    [Fact]
    public void ANewcomer_NeedsToBeInThePage()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(newcomers:
        [
            new Newcomer("Homme aux bandages", "Mystérieux", "Il attend.", "un Homme aux bandages attend en silence", null,
                [new TraitScore("loyauté", 40)]),
            new Newcomer("Le Spectre", "Menace", "Il hante.", "Le Spectre surgit.", null, null),
            new Newcomer("l'apprentie", "Doublon", "Encore Ilse.", null, null, null),
        ]));

        outcome.Register.Select(c => c.Name).Should().Equal("Ilse Varn", "Homme aux bandages");
        var newcomer = outcome.Register[1];
        newcomer.Should().BeEquivalentTo(new { Role = "Mystérieux", Summary = "Il attend.", Met = true, FromUniverse = false });
        newcomer.Personality!["loyauté"].Should().Be(40);
        outcome.Rejected.Should().ContainSingle(l => l.StartsWith("Le Spectre"));
    }

    // ---------- Scene ----------

    [Fact]
    public void TheScene_AdvancesTheClock_FollowsThePlace_AndListsWhoIsPresent()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse, Master), Report(
            scene: new SceneUpdate(3, "semaine", "la halle aux cendres", ["Ilse", "le maître cartographe", "Inconnu"])));

        outcome.Scene.ElapsedMinutes.Should().Be(3 * 10_080);
        outcome.Scene.Place.Should().Be("La Halle aux Cendres", "a universe place keeps its own spelling");
        outcome.Scene.Present.Should().Equal("Ilse Varn", "Le Maître cartographe");
        outcome.Register.Should().OnlyContain(c => c.Met && c.Place == "La Halle aux Cendres");
    }

    [Fact]
    public void WithoutAReport_TheNamedCharactersAreMet_AndTheClockStays()
    {
        var outcome = CharacterRegister.Apply(Input(Master, Absent with { Met = false }), null);

        outcome.Register.Single(c => c.Name == "Le Maître cartographe").Met.Should().BeTrue();
        outcome.Register.Single(c => c.Name == "Orvane").Met.Should().BeFalse();
        outcome.Scene.Should().BeEquivalentTo(new SceneState(0, "La Tour", ["Le Maître cartographe"]));
    }

    [Fact]
    public void Describe_SaysWhatWasAppliedAndRejected()
    {
        var outcome = new RegisterOutcome([], new SceneState(60, "La Tour", ["Ilse"]), ["Ilse · pudeur 80 → 77 (-3)"], ["Orvane · rejeté : absent de la page"]);

        outcome.Describe(SceneSettings.Default).Should().Be(
            "Scène : moment : Jour 1, matin · lieu : La Tour · présents : Ilse\n✓ Ilse · pudeur 80 → 77 (-3)\n✗ Orvane · rejeté : absent de la page");
    }
}
