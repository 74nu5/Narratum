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
    private static readonly IReadOnlyList<string> Fields = ["haut", "bas", "chaussures", "accessoires", "cheveux"];

    private const string Page =
        "Ilse enfile un pull de laine gris. Elle rougit quand le Maître la regarde. « Tu es en retard », dit-il. "
        + "Dans l'escalier, un Homme aux bandages attend en silence. Trois semaines plus tard, la tour a changé. "
        + "Ses doigts gantés tremblent. Elle retire ses gants et les pose sur la table. Ses cheveux se défont.";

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
        IReadOnlyList<AppearanceGesture>? gestures = null,
        IReadOnlyList<TraitShift>? shifts = null,
        IReadOnlyList<TraitScore>? initial = null,
        string? evolution = null)
        => new(name, evolution, facts, aliases, gestures, shifts, initial);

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
    [InlineData("Elle retire ses gants.", true)]
    [InlineData("Ilse rougit quand le Maître la regarde.", false)]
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
    public void Gestures_KeepTheInventory_InPageOrder()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(
        [
            Update("Ilse Varn", gestures:
            [
                new AppearanceGesture("haut", "pull de laine gris", "met", "Ilse enfile un pull de laine gris."),
                new AppearanceGesture("Accessoires", "gants de laine", "met", "Ses doigts gantés tremblent."),
                new AppearanceGesture("accessoires", "gants de laine", "retire", "Elle retire ses gants et les pose sur la table."),
                new AppearanceGesture("cheveux", "défaits", "change", "Ses cheveux se défont."),
            ]),
        ]));

        var ilse = outcome.Register.Single();
        ilse.Appearance.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["haut"] = "chemisier blanc, pull de laine gris",
            ["cheveux"] = "défaits",
        }, "the gloves went on then came off: the field is empty again");
        ilse.History!.Where(h => h.Kind == "apparence").Select(h => $"{h.Key} {h.Reason}")
            .Should().Equal("haut met", "accessoires met", "accessoires retire", "cheveux change");
        outcome.Applied.Should().Contain(["Ilse Varn · accessoires : + gants de laine", "Ilse Varn · accessoires : − gants de laine"]);
    }

    [Fact]
    public void AGesture_NeedsItsPassage_ThatNamesTheItem()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(
        [
            Update("Ilse Varn", gestures:
            [
                new AppearanceGesture("accessoires", "lunettes cerclées", "met", "Ses doigts gantés tremblent."),
                new AppearanceGesture("accessoires", "gants", "met", "Elle enfile ses gants de cuir."),
                new AppearanceGesture("chapeau", "béret", "met", "Ilse enfile un pull de laine gris."),
                new AppearanceGesture("haut", "pull", "retire puis met", "Ilse enfile un pull de laine gris."),
            ]),
        ]));

        outcome.Register.Single().Appearance.Should().BeEquivalentTo(new Dictionary<string, string> { ["haut"] = "chemisier blanc" });
        outcome.Rejected.Should().HaveCount(4);
        outcome.Rejected.Should().Contain(l => l.Contains("lunettes") && l.Contains("ne nomme pas"));
        outcome.Rejected.Should().Contain(l => l.Contains("gants") && l.Contains("introuvable"));
        outcome.Rejected.Should().Contain(l => l.Contains("chapeau"));
        outcome.Rejected.Should().Contain(l => l.Contains("retire puis met"));
        outcome.Rejected.Should().Contain(l => l.Contains("cité : « Elle enfile ses gants de cuir. »"));
    }

    [Fact]
    public void AGestureThatChangesNothing_LeavesNoTrace()
    {
        var dressed = Ilse with { Appearance = new Dictionary<string, string> { ["haut"] = "pull de laine gris" } };
        var outcome = CharacterRegister.Apply(Input(dressed), Report(
        [
            Update("Ilse Varn", gestures:
            [
                new AppearanceGesture("haut", "Pull de laine gris", "met", "Ilse enfile un pull de laine gris."),
                new AppearanceGesture("accessoires", "gants", "retire", "Elle retire ses gants et les pose sur la table."),
            ]),
        ]));

        outcome.Register.Single().Appearance.Should().BeEquivalentTo(new Dictionary<string, string> { ["haut"] = "pull de laine gris" },
            "the same item worn again replaces itself, and gloves never recorded cannot come off");
        outcome.Register.Single().History!.Should().NotContain(h => h.Kind == "apparence" && h.Key == "accessoires");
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
    public void AFirstAppearance_TakesStartingScores_AndMarksTheCharacterMet()
    {
        var outcome = CharacterRegister.Apply(Input(Master), Report(
            [Update("Le Maître cartographe", initial: [new TraitScore("volonté", 140), new TraitScore("pudeur", 30)])],
            scene: new SceneUpdate(0, null, null, ["Le Maître cartographe"])));

        var master = outcome.Register.Single();
        master.Met.Should().BeTrue();
        master.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["volonté"] = 100, ["pudeur"] = 30 });
    }

    // ---------- What the narrator sees (lot 5) ----------

    [Fact]
    public void ForNarrator_TakesThePresentAndThoseTheRequestNames()
    {
        var scene = new SceneState(0, "La Tour", ["Ilse Varn"]);

        CharacterRegister.ForNarrator([Ilse, Master, Absent], scene, "Parler au Maître de la carte").Select(c => c.Name)
            .Should().Equal("Ilse Varn", "Le Maître cartographe");
        CharacterRegister.ForNarrator([Ilse, Master, Absent], new SceneState(), null).Should().BeEmpty();
    }

    [Fact]
    public void DescribeForNarrator_GivesWhatTheyWear_TheirPersonality_AndTheirSecret()
    {
        var ilse = Ilse with
        {
            Appearance = new Dictionary<string, string> { ["haut"] = "pull de laine gris", ["accessoires"] = "gants de laine" },
            Evolution = "Elle ose davantage.",
            KeyFacts = ["Un", "Deux", "Trois", "Quatre"],
            Secret = "Elle dessine en dormant.",
        };

        CharacterRegister.DescribeForNarrator([ilse, Master]).Should().Be(
            "\n- Ilse Varn : porte haut = pull de laine gris ; accessoires = gants de laine"
            + " | personnalité (0 = pas du tout, 100 = extrêmement) : pudeur 80"
            + " | où il en est : Elle ose davantage. | ces dernières pages : Deux ; Trois ; Quatre"
            + " | son secret (à faire sentir par des indices seulement — un silence, un geste, un détail ; jamais d'aveu, jamais le nom) : Elle dessine en dormant."
            + "\n- Le Maître cartographe (pas encore rencontré) : porte (rien de noté)");
        CharacterRegister.DescribeForNarrator([]).Should().BeNull();
        CharacterRegister.AppearanceFacts([ilse, Master]).Should().Equal(
            "Au début de la page, Ilse Varn porte : haut = pull de laine gris ; accessoires = gants de laine");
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
            scene: new SceneUpdate(3, "semaine", "la halle aux cendres", ["Ilse", "le maître cartographe", "Inconnu"],
                TimeProof: "Trois semaines plus tard", PlaceProof: "Trois semaines plus tard, la tour a changé.")));

        outcome.Scene.ElapsedMinutes.Should().Be(3 * 10_080);
        outcome.Scene.Place.Should().Be("La Halle aux Cendres", "a universe place keeps its own spelling");
        outcome.Scene.Present.Should().Equal("Ilse Varn", "Le Maître cartographe");
        outcome.Register.Should().OnlyContain(c => c.Met && c.Place == "La Halle aux Cendres");
    }

    [Fact]
    public void WithoutAReport_TheNamedCharactersAreMet_TheClockStays_AndThosePresentStay()
    {
        // Seen on the run of 30/11/2026: « everyone the page names » put a dead man in the scene.
        var input = Input(Ilse, Master, Absent with { Met = false }) with { SceneBefore = new SceneState(0, "La Tour", ["Ilse Varn"]) };

        var outcome = CharacterRegister.Apply(input, null);

        outcome.Register.Single(c => c.Name == "Le Maître cartographe").Met.Should().BeTrue();
        outcome.Register.Single(c => c.Name == "Orvane").Met.Should().BeFalse();
        outcome.Scene.Should().BeEquivalentTo(new SceneState(0, "La Tour", ["Ilse Varn"]), "named is not present");
    }

    [Fact]
    public void MoreThanAnHour_WithoutAPassageThatShowsIt_IsBroughtBackToAnHour()
    {
        // Seen on the run of 30/11/2026: an office scene at 9 h, a few exchanges, ended at 18 h.
        var outcome = CharacterRegister.Apply(Input(Ilse), Report(
            scene: new SceneUpdate(9, "heure", null, ["Ilse Varn"], "soir", TimeProof: "La journée s'achève enfin.")));

        outcome.Scene.ElapsedMinutes.Should().Be(StoryClock.MaxUnprovenMinutes);
        outcome.Rejected.Should().ContainSingle(l => l.StartsWith("durée ramenée à 60 minutes") && l.Contains("La journée s'achève"));
    }

    [Fact]
    public void ANewPlace_NeedsThePassageThatShowsIt()
    {
        var unproven = CharacterRegister.Apply(Input(Ilse), Report(
            scene: new SceneUpdate(10, "minute", "La Halle aux Cendres", ["Ilse Varn"], PlaceProof: "Elle entre dans la halle.")));
        var proven = CharacterRegister.Apply(Input(Ilse), Report(
            scene: new SceneUpdate(10, "minute", "La Halle aux Cendres", ["Ilse Varn"], PlaceProof: "Dans l'escalier, un Homme aux bandages attend")));

        // The second live run of 30/11/2026: the quote was a paraphrase, but the page ends at the reception.
        var namedAtTheEnd = CharacterRegister.Apply(
            Input(Ilse) with { PageText = "Ilse range ses cartes dans la tour. Elle descend l'escalier. Elle traverse enfin la halle aux cendres, déserte." },
            Report(scene: new SceneUpdate(10, "minute", "La Halle aux Cendres", ["Ilse Varn"], PlaceProof: "Ilse arrive à la halle.")));
        namedAtTheEnd.Scene.Place.Should().Be("La Halle aux Cendres");

        unproven.Scene.Place.Should().Be("La Tour");
        unproven.Rejected.Should().ContainSingle(l => l.StartsWith("lieu « La Halle aux Cendres » rejeté"));
        proven.Scene.Place.Should().Be("La Halle aux Cendres");
    }

    [Fact]
    public void SomeoneNeitherPresentBeforeNorNamed_IsNotMadePresent()
    {
        var outcome = CharacterRegister.Apply(Input(Ilse, Absent), Report(scene: new SceneUpdate(10, "minute", null, ["Ilse Varn", "Orvane"])));

        outcome.Scene.Present.Should().Equal("Ilse Varn");
        outcome.Rejected.Should().ContainSingle(l => l.StartsWith("Orvane · rejeté des présents"));
    }

    [Fact]
    public void AReportWhosePassagesAreNoneInThePage_DescribesAnotherPage()
    {
        var elsewhere = new CharacterReport(
            [new CharacterUpdate("Ilse Varn", null, null, null,
                [new AppearanceGesture("haut", "chemisier", "met", "Je porte toujours mon chemisier blanc, trempé par la pluie.")],
                [new TraitShift("pudeur", 3, "Elle hésite.", "Elle se lève de son fauteuil avec un craquement.")], null)],
            []);
        var here = elsewhere with { Newcomers = [new Newcomer("Homme aux bandages", null, null, "un Homme aux bandages attend en silence", null, null)] };

        CharacterRegister.DescribesAnotherPage(elsewhere, Page).Should().BeTrue();
        CharacterRegister.DescribesAnotherPage(here, Page).Should().BeFalse("one passage of the page is enough");
        CharacterRegister.DescribesAnotherPage(new CharacterReport([], []), Page).Should().BeFalse("nothing cited, nothing to judge");
    }

    [Fact]
    public void Describe_SaysWhatWasAppliedAndRejected()
    {
        var outcome = new RegisterOutcome([], new SceneState(60, "La Tour", ["Ilse"]), ["Ilse · pudeur 80 → 77 (-3)"], ["Orvane · rejeté : absent de la page"]);

        outcome.Describe(SceneSettings.Default).Should().Be(
            "Scène : moment : Jour 1, matin · lieu : La Tour · présents : Ilse\n✓ Ilse · pudeur 80 → 77 (-3)\n✗ Orvane · rejeté : absent de la page");
    }
}
