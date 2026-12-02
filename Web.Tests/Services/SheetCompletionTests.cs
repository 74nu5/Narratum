using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>Every register full before the player's first choice (author's rule of 29/11/2026).</summary>
public sealed class SheetCompletionTests
{
    private static readonly IReadOnlyList<string> Fields = ["haut", "chaussures", "tatouages"];
    private static readonly IReadOnlyList<string> Traits = ["pudeur", "volonté"];

    private static readonly CharacterProfile Ilse = new(
        "Ilse Varn", "", "Apprentie cartographe, timide.", "", [], Summary: "Apprentie", Playable: true, FromUniverse: true, Met: true,
        Appearance: new Dictionary<string, string> { ["haut"] = "pull gris" },
        Personality: new Dictionary<string, int> { ["pudeur"] = 80 });

    private static readonly CharacterProfile Master = new("Le Maître", "", "Vieux cartographe.", "", [], FromUniverse: true);

    private static readonly CharacterProfile Full = new(
        "Bran", "", "", "", [], Met: true,
        Appearance: new Dictionary<string, string> { ["haut"] = "veste", ["chaussures"] = "bottes", ["tatouages"] = "aucun" },
        Personality: new Dictionary<string, int> { ["pudeur"] = 10, ["volonté"] = 90 });

    [Fact]
    public void NeedingCompletion_OnPageOne_TakesEverySheetLackingAValue_PlayedFirst()
        => CharacterRegister.NeedingCompletion([Master, Full, Ilse], [], 1, Traits, Fields, [], "Ilse Varn")
            .Select(c => c.Name).Should().Equal("Ilse Varn", "Le Maître");

    [Fact]
    public void NeedingCompletion_Later_TakesOnlyTheCharactersJustMet_InTheScene()
    {
        var newcomer = Master with { Name = "Garde", Met = true };
        var takenOff = Ilse with { History = [new RegisterChange(3, "apparence", "chaussures", "bottes", null, Proof: "Elle retire ses bottes.")] };

        CharacterRegister.NeedingCompletion([Master, Full, takenOff, newcomer], [Master, Full, takenOff], 4, Traits, Fields, ["Garde", "Ilse Varn"], null)
            .Select(c => c.Name).Should().Equal(["Garde"], "Ilse, met before, keeps a value emptied since");
        CharacterRegister.NeedingCompletion([newcomer], [], 4, Traits, Fields, [], null)
            .Should().BeEmpty("only named, not in the scene: nothing to dress yet");
    }

    [Fact]
    public void NeedingCompletion_TakesSomeoneOnlyNamedBefore_WhenTheyFirstComeIntoTheScene()
    {
        // The live bench of 01/12/2026: heirs named in a conversation were dressed from nothing.
        var namedBefore = Master with { Name = "Sophie Vasseur", Met = true };

        CharacterRegister.NeedingCompletion([namedBefore], [namedBefore], 7, Traits, Fields, ["Sophie Vasseur"], null)
            .Select(c => c.Name).Should().Equal("Sophie Vasseur");
    }

    [Fact]
    public void NeedingCompletion_TakesThemAll_ThosePresentFirst()
    {
        var register = Enumerable.Range(1, 6).Select(i => Master with { Name = $"Garde {i}" }).ToList();

        CharacterRegister.NeedingCompletion(register, [], 1, Traits, Fields, ["Garde 6"], null)
            .Select(c => c.Name).Should().Equal("Garde 6", "Garde 1", "Garde 2", "Garde 3", "Garde 4", "Garde 5");
    }

    [Fact]
    public void Complete_FillsOnlyWhatIsMissing_ClampsScores_AndNotesTheInference()
    {
        var applied = new List<string>();
        var completion = new SheetCompletion([new CharacterCompletion("ilse varn",
            [new FieldValue("Haut", "robe rouge"), new FieldValue("chaussures", "sabots"), new FieldValue("chapeau", "melon")],
            [new TraitScore("pudeur", 5), new TraitScore("Volonté", 140)])]);

        var ilse = CharacterRegister.Complete([Ilse, Full], ["Ilse Varn"], completion, Traits, Fields, 1, applied)[0];

        ilse.Appearance.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["haut"] = "pull gris", ["chaussures"] = "sabots", ["tatouages"] = CharacterRegister.Unspecified,
        });
        ilse.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["pudeur"] = 80, ["volonté"] = 100 });
        ilse.History!.Select(h => $"{h.Key} {h.After} ({h.Reason})").Should().Equal(
            "chaussures sabots (valeur de départ déduite)", "volonté 100 (valeur de départ déduite)");
        applied.Should().Equal("Ilse Varn · fiche complétée : 2 valeurs déduites, 1 neutre");
    }

    [Fact]
    public void Complete_WithNoAnswer_LeavesNoHole()
    {
        var master = CharacterRegister.Complete([Master], ["Le Maître"], null, Traits, Fields, 1, [])[0];

        master.Appearance.Should().HaveCount(3).And.OnlyContain(a => a.Value == CharacterRegister.Unspecified);
        master.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["pudeur"] = 50, ["volonté"] = 50 });
        CharacterRegister.Lacks(master, Traits, Fields).Should().BeFalse();
    }

    [Fact]
    public void Complete_LeavesTheSheetsNotAskedAbout()
    {
        IReadOnlyList<CharacterProfile> register = [Ilse, Master];

        CharacterRegister.Complete(register, ["Ilse Varn"], null, Traits, Fields, 1, [])[1].Should().Be(Master);
    }

    [Fact]
    public void Placeholder_IsHiddenFromTheNarratorAndTheConsistencyAgent()
    {
        var master = CharacterRegister.Complete([Master with { Met = true }], ["Le Maître"], null, Traits, Fields, 1, [])[0];
        var dressed = master with { Appearance = new Dictionary<string, string>(master.Appearance!) { ["haut"] = "toge" } };

        CharacterRegister.AppearanceFacts([master]).Should().BeEmpty();
        CharacterRegister.AppearanceFacts([dressed]).Should().Equal("Au début de la page, Le Maître porte : haut = toge");
        CharacterRegister.DescribeForNarrator([master]).Should().NotContain(CharacterRegister.Unspecified);
    }

    [Fact]
    public void AGesture_ReplacesThePlaceholder()
    {
        const string page = "Le Maître enfile une toge noire.";
        var master = CharacterRegister.Complete([Master with { Met = true }], ["Le Maître"], null, Traits, Fields, 1, [])[0];

        var outcome = CharacterRegister.Apply(
            new RegisterInput([master], new SceneState(0, "La Tour", []), SceneSettings.Default, 2, page, Traits, Fields, ["La Tour"]),
            new SceneReport(new SceneUpdate(0, "minute", null, ["Le Maître"]),
                [new CharacterUpdate("Le Maître", null, null, null, [new AppearanceGesture("haut", "toge noire", "met", page)], null, null)],
                null));

        outcome.Register.Single().Appearance!["haut"].Should().Be("toge noire");
    }

    [Fact]
    public void CompleteSheets_ListsWhatIsKnown_AndAsksForEveryMissingValue()
    {
        var prompt = AnalystPrompts.CompleteSheets([Ilse], Fields, Traits);

        prompt.Should().Contain("- Ilse Varn — Apprentie — Apprentie cartographe, timide.")
            .And.Contain("déjà noté : haut = pull gris")
            .And.Contain("déjà noté : pudeur 80")
            .And.Contain("apparence à donner : chaussures, tatouages")
            .And.Contain("traits à noter : volonté")
            .And.Contain("Ne laisse aucun champ ni aucun trait de côté.");
    }
}
