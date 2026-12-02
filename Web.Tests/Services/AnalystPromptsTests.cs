using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The analysis agents' prompts (step 2). What matters most: every agent of a page opens its
/// message with the very same context, so the server reads it once (design 2.E).
/// </summary>
public sealed class AnalystPromptsTests
{
    private static readonly StoryWorld World = new(
        "Le Pont des Verriers", "Fantasy", "Une cité de souffleurs de verre",
        Characters: [new WorldCharacter("Livia", "Apprentie souffleuse")]);

    private const string Page = "Livia approche sa bouche du moule. Le verre attend son souffle.";

    [Fact]
    public void EveryPostPageAgent_OpensWithTheSameContext()
    {
        var context = AnalystPrompts.PageContext(World, "Livia doit finir le pont avant midi.", "Souffler", Page);

        var requests = new[]
        {
            AnalystPrompts.Request(context, "Cohérence", AnalystPrompts.Consistency(["Livia a peur du feu"])),
            AnalystPrompts.Request(context, "Scène et personnages", AnalystPrompts.Characters(null, "jours", [], ["Livia"], ["haut"], ["pudeur"])),
            AnalystPrompts.Request(context, "Choix", AnalystPrompts.Choices()),
            AnalystPrompts.Request(context, "Secrets", AnalystPrompts.Secrets()),
            AnalystPrompts.Request(context, "Prompt d'image", AnalystPrompts.ImagePrompt()),
        };

        requests.Should().OnlyContain(r => r.StartsWith(context + "\n\n=== CONSIGNE : ", StringComparison.Ordinal));
        requests.Should().OnlyContain(r => r.EndsWith(AnalystPrompts.FrenchOnly, StringComparison.Ordinal));
        requests.Select(r => r[context.Length..]).Should().OnlyHaveUniqueItems("only the end tells the agents apart");
    }

    [Fact]
    public void PageContext_FollowsTheOrderBibleSummaryIntentPage()
    {
        var context = AnalystPrompts.PageContext(World, "Le résumé.", "L'intention.", Page);

        var bible = context.IndexOf("BIBLE DE L'UNIVERS", StringComparison.Ordinal);
        var summary = context.IndexOf("RÉSUMÉ DE L'HISTOIRE", StringComparison.Ordinal);
        var intent = context.IndexOf("INTENTION DU JOUEUR", StringComparison.Ordinal);
        var page = context.IndexOf("DERNIÈRE PAGE", StringComparison.Ordinal);

        bible.Should().Be(0);
        summary.Should().BeGreaterThan(bible);
        intent.Should().BeGreaterThan(summary);
        page.Should().BeGreaterThan(intent);
        context.Should().Contain("Le Pont des Verriers").And.Contain("Apprentie souffleuse").And.EndWith(Page);
    }

    [Fact]
    public void PageContext_PutsTheEndOfThePreviousPageBetweenSummaryAndIntent()
    {
        var previous = new string('x', 2000) + " Livia marche pieds nus dans la cendre.";

        var context = AnalystPrompts.PageContext(World, "Le résumé.", "L'intention.", Page, previous);

        var summary = context.IndexOf("RÉSUMÉ DE L'HISTOIRE", StringComparison.Ordinal);
        var previousPage = context.IndexOf("FIN DE LA PAGE PRÉCÉDENTE", StringComparison.Ordinal);
        var intent = context.IndexOf("INTENTION DU JOUEUR", StringComparison.Ordinal);
        previousPage.Should().BeGreaterThan(summary).And.BeLessThan(intent);
        context.Should().Contain("Livia marche pieds nus dans la cendre.");
        context.Should().NotContain(new string('x', AnalystPrompts.PreviousPageChars + 1), "only the end of a long page is kept");
    }

    [Fact]
    public void PageContext_WithoutBibleSummaryOrIntent_StillReadsWell()
    {
        var context = AnalystPrompts.PageContext(null, null, null, Page);

        context.Should().StartWith("RÉSUMÉ DE L'HISTOIRE AVANT CETTE PAGE :\n(histoire à peine commencée)");
        context.Should().NotContain("INTENTION DU JOUEUR").And.NotContain("BIBLE");
    }

    [Fact]
    public void MemoryPrompts_ShareTheBible_AndSayWhatToKeep()
    {
        var bibleEnd = AnalystPrompts.PageContext(World, "résumé", null, Page).IndexOf("RÉSUMÉ DE L'HISTOIRE", StringComparison.Ordinal);
        var bible = AnalystPrompts.PageContext(World, "résumé", null, Page)[..bibleEnd];

        var page = AnalystPrompts.StandalonePageSummary(World, 4, "Livia court vers le lac.");
        var chapter = AnalystPrompts.ChapterSummary(World, 2, [(9, "Livia part."), (10, "Le Verrier les voit.")]);
        var global = AnalystPrompts.GlobalSummary(World, "Avant.", 2, "Le chapitre 2.");

        foreach (var prompt in new[] { page, chapter, global })
            prompt.Should().StartWith(bible).And.EndWith(AnalystPrompts.FrenchOnly);

        page.Should().Contain("PAGE 4 :\nLivia court vers le lac.");
        chapter.Should().Contain("- Page 9 : Livia part.").And.Contain("mise en place");
        global.Should().Contain("RÉSUMÉ GLOBAL DE L'HISTOIRE JUSQU'ICI :\nAvant.").And.Contain("CHAPITRE 2, QUI VIENT DE SE CLORE :\nLe chapitre 2.");
        AnalystPrompts.GlobalSummary(World, null, 1, "Le chapitre 1.").Should().NotContain("JUSQU'ICI");
        AnalystPrompts.PageSummary().Should().Contain("DERNIÈRE PAGE").And.Contain("tenue");
    }

    [Fact]
    public void Characters_ShowsOnlyTheCharactersOfThePage_WithTheirState()
    {
        var livia = new CharacterProfile(
            "Livia", "", "", "", Enumerable.Range(1, 10).Select(i => $"Fait {i:00}").ToList(),
            Aliases: ["la Souffleuse"], Summary: "Apprentie souffleuse", Met: true,
            Appearance: new Dictionary<string, string> { ["haut"] = "tablier de cuir" },
            Personality: new Dictionary<string, int> { ["pudeur"] = 80 });

        var instruction = AnalystPrompts.Characters(
            "moment : Jour 2, soir · lieu : la Halle", "temps compté en jours", [livia], ["le Maître"], ["haut", "bas"], ["pudeur", "volonté"]);

        instruction.Should().Contain("SCÈNE AU DÉBUT DE LA PAGE : moment : Jour 2, soir · lieu : la Halle (temps compté en jours).")
            .And.Contain("- Livia (aussi : la Souffleuse) — Apprentie souffleuse | apparence : haut = tablier de cuir ; bas = ? | personnalité : pudeur 80 | faits récents : Fait 08 ; Fait 09 ; Fait 10")
            .And.Contain("AUTRES PERSONNAGES CONNUS, ABSENTS DE LA PAGE : le Maître.")
            .And.Contain("CHAMPS D'APPARENCE PERMIS : haut, bas.")
            .And.Contain("TRAITS DE PERSONNALITÉ PERMIS (notés de 0 à 100) : pudeur, volonté.")
            .And.Contain("passage EXACT")
            .And.Contain("« Gestures »").And.Contain("« retire »").And.Contain("accessoires")
            .And.NotContain("Fait 07", "only the latest facts are shown");
    }

    [Fact]
    public void Characters_FlagsACharacterNotMetYet_AndAnEmptyScene()
    {
        var instruction = AnalystPrompts.Characters(null, "jours", [new CharacterProfile("Ilse", "", "", "", [])], [], ["haut"], ["pudeur"]);

        instruction.Should().Contain("SCÈNE AU DÉBUT DE LA PAGE : inconnue")
            .And.Contain("- Ilse [pas encore rencontré]")
            .And.Contain("ABSENTS DE LA PAGE : aucun.");
    }

    [Fact]
    public void Consistency_ListsLearnedFacts_OrSaysThereAreNone()
    {
        AnalystPrompts.Consistency([]).Should().Contain("(aucun fait établi en dehors de la bible)");

        var many = AnalystPrompts.Consistency(Enumerable.Range(1, 50).Select(i => $"Fait {i}").Append("Fait 1"));
        many.Should().Contain("40. Fait 40").And.NotContain("Fait 41");
    }

    [Fact]
    public void Consistency_PointsAtConcreteDetails()
        => AnalystPrompts.Consistency(["Livia Sombreverre : Marche pieds nus dans la cendre"])
            .Should().Contain("1. Livia Sombreverre : Marche pieds nus dans la cendre")
            .And.Contain("chaussures")
            .And.Contain("fin de la page précédente");

    [Fact]
    public void System_IsInFrenchAndKeepsTheSafetyNet()
    {
        AnalystPrompts.System.Should().StartWith("Tu es l'analyste");
        // P2 (C14): the language order once, at the end of each message, no longer in the system prompt too.
        AnalystPrompts.System.Should().NotContain(AnalystPrompts.FrenchOnly);
        AnalystPrompts.Request("Contexte.", "Choix", "Consigne.").Should().EndWith(AnalystPrompts.FrenchOnly);
    }
}
