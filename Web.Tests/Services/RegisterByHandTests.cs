using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>The register changed by hand under the page (lot 6; decision Q6).</summary>
public sealed class RegisterByHandTests
{
    private static readonly CharacterProfile Ilse = new(
        "Ilse Varn", "", "Apprentie.", "Elle doute.", ["Elle est myope"], Aliases: ["l'apprentie"], Summary: "Apprentie cartographe",
        FromUniverse: true, Met: true,
        Appearance: new Dictionary<string, string> { ["haut"] = "pull gris", ["accessoires"] = "gants de laine" },
        Personality: new Dictionary<string, int> { ["pudeur"] = 80, ["volonté"] = 60 },
        History: [new RegisterChange(2, "fait", "fait", null, "Elle est myope")]);

    private static readonly CharacterProfile Duplicate = new(
        "La Myope", "Protagoniste", "Une apprentie qui y voit mal.", "", ["Elle a perdu ses lunettes", "Elle est myope."],
        Aliases: ["Ilse"], Secret: "Elle dessine en dormant.", Met: true,
        Appearance: new Dictionary<string, string> { ["haut"] = "chemisier", ["chaussures"] = "bottes" },
        Personality: new Dictionary<string, int> { ["pudeur"] = 20, ["loyauté"] = 70 },
        History: [new RegisterChange(1, "arrivée", "La Myope", null, "Une apprentie")]);

    private static readonly CharacterProfile Spectre = new("Structure d'ombre", "Objet", "", "", []);

    [Fact]
    public void Correct_ReplacesWhatIsGiven_ClearsWhatIsEmpty_AndNotesEachChange()
    {
        var register = CharacterRegister.Correct([Ilse, Spectre], "Ilse Varn", new CharacterCorrection(
            "Elle ose.",
            new Dictionary<string, string> { ["haut"] = "pull gris", ["accessoires"] = "", ["bas"] = "jupe plissée" },
            new Dictionary<string, int?> { ["pudeur"] = 150, ["volonté"] = null, ["loyauté"] = 40 }), page: 5);

        var ilse = register[0];
        ilse.Evolution.Should().Be("Elle ose.");
        ilse.Appearance.Should().BeEquivalentTo(new Dictionary<string, string> { ["haut"] = "pull gris", ["bas"] = "jupe plissée" });
        ilse.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["pudeur"] = 100, ["loyauté"] = 40 });
        ilse.History!.Where(h => h.Page == 5).Select(h => $"{h.Kind} {h.Key} {h.Before ?? "∅"}→{h.After ?? "∅"}").Should().BeEquivalentTo(
            "apparence accessoires gants de laine→∅", "apparence bas ∅→jupe plissée",
            "trait pudeur 80→100", "trait volonté 60→∅", "trait loyauté ∅→40", "évolution évolution Elle doute.→Elle ose.");
        ilse.History!.Where(h => h.Page == 5).Should().OnlyContain(h => h.Reason == CharacterRegister.ByHand);
        register[1].Should().Be(Spectre);
    }

    [Fact]
    public void Merge_FoldsTheDuplicateIn_KeepingWhatTheKeptSheetHas()
    {
        var register = CharacterRegister.Merge([Ilse, Duplicate, Spectre], "Ilse Varn", "La Myope", page: 6);

        register.Select(c => c.Name).Should().Equal("Ilse Varn", "Structure d'ombre");
        var ilse = register[0];
        ilse.Aliases.Should().Equal("l'apprentie", "La Myope");
        ilse.KeyFacts.Should().Equal("Elle est myope", "Elle a perdu ses lunettes");
        ilse.Description.Should().Be("Apprentie.");
        ilse.Role.Should().Be("Protagoniste", "the kept sheet had none");
        ilse.Secret.Should().Be("Elle dessine en dormant.");
        ilse.Appearance.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["haut"] = "pull gris", ["accessoires"] = "gants de laine", ["chaussures"] = "bottes",
        });
        ilse.Personality.Should().BeEquivalentTo(new Dictionary<string, int> { ["pudeur"] = 80, ["volonté"] = 60, ["loyauté"] = 70 });
        ilse.History!.Select(h => h.Page).Should().BeInAscendingOrder();
        ilse.History![^1].Should().Be(new RegisterChange(6, "fusion", "La Myope", "La Myope", "Ilse Varn", CharacterRegister.ByHand));
    }

    [Fact]
    public void Merge_OfAnUnknownOrTheSameSheet_ChangesNothing()
    {
        IReadOnlyList<CharacterProfile> register = [Ilse, Duplicate];

        CharacterRegister.Merge(register, "Ilse Varn", "Personne", 3).Should().BeSameAs(register);
        CharacterRegister.Merge(register, "Ilse Varn", "Ilse Varn", 3).Should().BeSameAs(register);
    }

    [Fact]
    public void Remove_TakesTheSheetOut_AndTheSceneForgetsIt()
    {
        CharacterRegister.Remove([Ilse, Spectre], "Structure d'ombre").Select(c => c.Name).Should().Equal("Ilse Varn");

        var scene = new SceneState(60, "La Tour", ["Ilse Varn", "La Myope", "Structure d'ombre"]);
        CharacterRegister.RenameInScene(scene, "Structure d'ombre", null).Present.Should().Equal("Ilse Varn", "La Myope");
        CharacterRegister.RenameInScene(scene, "La Myope", "Ilse Varn").Present.Should().Equal("Ilse Varn", "Structure d'ombre");
    }

    [Fact]
    public void ToSheet_TakesTheWholeSheet_ToTheUniverse()
        => CharacterRegister.ToSheet(Duplicate with { Place = "La Tour" }).Should().BeEquivalentTo(new WorldCharacter(
            "La Myope", "Une apprentie qui y voit mal.", false, ["Ilse"], null, "La Tour", null, "Elle dessine en dormant.",
            new Dictionary<string, int> { ["pudeur"] = 20, ["loyauté"] = 70 },
            new Dictionary<string, string> { ["haut"] = "chemisier", ["chaussures"] = "bottes" }));
}
