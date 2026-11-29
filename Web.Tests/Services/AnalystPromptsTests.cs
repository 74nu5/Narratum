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
            AnalystPrompts.Request(context, "Personnages", AnalystPrompts.Characters([], ["Livia"])),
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
    public void Characters_WithAPreviousRoster_AsksToUpdateIt()
    {
        var roster = new List<CharacterProfile>
        {
            new("Livia", "protagoniste", "Apprentie souffleuse", "Gagne en assurance", ["A promis le pont"]),
        };

        var instruction = AnalystPrompts.Characters(roster, ["Livia"]);

        instruction.Should().Contain("FICHES ACTUELLES");
        instruction.Should().Contain("- Livia (protagoniste) : Apprentie souffleuse | Évolution : Gagne en assurance | Faits : A promis le pont");
        instruction.Should().Contain("UNIQUEMENT ce que la DERNIÈRE PAGE apporte").And.Contain("sans recopier");
    }

    [Fact]
    public void Characters_ShowsOnlyTheLatestFactsOfALongSheet()
    {
        var facts = Enumerable.Range(1, 20).Select(i => $"Fait {i:00}").ToArray();
        var instruction = AnalystPrompts.Characters([new("Livia", "protagoniste", "", "", facts)], []);

        instruction.Should().Contain("Fait 20").And.Contain($"Fait {20 - AnalystPrompts.FactsShownPerCharacter + 1:00}");
        instruction.Should().NotContain($"Fait {20 - AnalystPrompts.FactsShownPerCharacter:00}");
    }

    [Fact]
    public void Characters_WithoutRoster_AsksForAFullCensus()
    {
        var instruction = AnalystPrompts.Characters([], []);

        instruction.Should().Contain("Recense TOUS les personnages").And.Contain("(aucun personnage prédéfini)");
        instruction.Should().NotContain("FICHES ACTUELLES");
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
        AnalystPrompts.System.Should().EndWith(AnalystPrompts.FrenchOnly);
    }
}
