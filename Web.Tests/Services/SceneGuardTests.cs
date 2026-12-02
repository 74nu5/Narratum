using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The scene guard and the counters agent. Seen on the live bench of 01/12/2026: an office talk with
/// Delorme and Hugo recorded as « accueil, Claire et Inès », and « Soupçons » at 0 for ten pages while
/// Delorme plainly evaded.
/// </summary>
public sealed class SceneGuardTests
{
    private static readonly IReadOnlyList<CharacterProfile> Register =
    [
        new("Claire Morel", "", "", "", []),
        new("Paul Delorme", "", "", "", [], Aliases: ["Maître Delorme", "Delorme"], Secret: "Il a fait disparaître le testament."),
        new("Hugo Delorme", "", "", "", [], Aliases: ["Hugo"]),
        new("Inès Barre", "", "", "", [], Aliases: ["Inès"]),
        new("Antoine Vasseur", "", "", "", []),
    ];

    private const string OfficeTalk =
        "« Une question pertinente », dit Delorme en croisant les mains. Hugo se raidit près de la bibliothèque. "
        + "Je repense à Antoine Vasseur. « Inès possède la clé », ajoute-t-il.";

    [Fact]
    public void WhoSpeaksOrActs_ButIsNotListedPresent_IsLeftOut()
        => CharacterRegister.SpeakersLeftOut(Register, OfficeTalk, ["Claire Morel", "Inès Barre"], "Claire Morel")
            .Should().Equal("Paul Delorme", "Hugo Delorme");

    [Fact]
    public void WhoIsOnlyNamed_HeardOnThePhone_OrPlayed_IsNotLeftOut()
    {
        const string Page = "Je pense à Delorme. Au téléphone, Hugo répond enfin. La voix d'Inès s'élève, étouffée. « Je viens », dit Claire Morel.";

        CharacterRegister.SpeakersLeftOut(Register, Page, [], "Claire Morel").Should().BeEmpty();
        CharacterRegister.SpeakersLeftOut(Register, OfficeTalk, ["Claire Morel", "Maître Delorme", "Hugo"], "Claire Morel")
            .Should().BeEmpty("listed under another name is listed");
    }

    [Fact]
    public void WhoSpokeBeforeTheLastDeparture_IsNotLeftOut()
    {
        // The live bench of 01/12/2026: Hélène spoke, then left; Claire left Hugo for the reception.
        const string Leaves = "« Je suis désolée », dit Inès. Elle prend son manteau et s'enfuit presque vers la porte. La porte se referme en silence derrière elle.";
        const string Goes = "« Je peux vous accompagner ? » demande Hugo. Je quitte le bureau de Maître Delorme et traverse l'accueil.";
        const string Arrives = "Claire sort du bureau de Maître Delorme et referme la porte capitonnée derrière elle. « Bonjour », dit Inès.";
        const string LetsIn = "Maman se tient sur le palier. Je referme la porte derrière elle. « Toujours aussi cosy », murmure-t-elle.";

        CharacterRegister.SpeakersLeftOut(Register, Leaves, ["Claire Morel"], "Claire Morel").Should().BeEmpty();
        CharacterRegister.SpeakersLeftOut(Register, Goes, ["Claire Morel"], "Claire Morel").Should().BeEmpty();
        CharacterRegister.SpeakersLeftOut(Register, Arrives, ["Claire Morel"], "Claire Morel").Should().Equal("Inès Barre");
        IReadOnlyList<CharacterProfile> withMother = [.. Register, new("Hélène Morel", "", "", "", [], Aliases: ["Hélène", "maman"])];
        CharacterRegister.SpeakersLeftOut(withMother, LetsIn, ["Claire Morel"], "Claire Morel")
            .Should().Equal(["Hélène Morel"], "a door closed behind a visitor lets her in, and « maman » is « Maman »");
        CharacterRegister.SpeakersLeftOut(Register, "Hugo se lève, maladroit. « Oui, père », murmure-t-il avant de se diriger vers la porte capitonnée.", ["Claire Morel"], "Claire Morel")
            .Should().BeEmpty();
        CharacterRegister.SpeakersLeftOut(Register, "Delorme ne la quitte pas des yeux. « Vraiment ? » dit Hugo. Hugo sort un dossier du tiroir.", ["Claire Morel"], "Claire Morel")
            .Should().Equal("Hugo Delorme");
    }

    [Fact]
    public void InAPageWithAnIntercom_WhoseUsualPlaceIsAnother_IsHeardNotThere()
    {
        // The live bench of 02/12/2026 (page 9): Inès answered the intercom, which the page named later.
        var register = Register.Select(c => c.Name == "Inès Barre" ? c with { Place = "Accueil du cabinet" } : c).ToList();
        const string Page = "« Maître Delorme n'a pas téléphoné », dit Inès. Je lâche l'interphone.";

        CharacterRegister.SpeakersLeftOut(register, Page, ["Claire Morel"], "Claire Morel", "Bureau de Maître Delorme").Should().BeEmpty();
        CharacterRegister.SpeakersLeftOut(register, "« Bonjour », dit Inès.", ["Claire Morel"], "Claire Morel", "Bureau de Maître Delorme")
            .Should().Equal(["Inès Barre"], "without a phone or an intercom, she is there");
    }

    [Fact]
    public void APassageTheSceneAgentCites_ButNotInThePage_IsInvented()
    {
        // The same bench, page 4: « bureau, Delorme et Hugo », backed by sentences of no page.
        var invented = new SceneUpdate(15, "minute", "Bureau de Maître Delorme", ["Claire Morel"],
            TimeProof: "Delorme consulte sa montre : « Dix heures. »",
            PlaceProof: "Hugo se raidit près de la bibliothèque.");

        CharacterRegister.InventedPassages(invented, OfficeTalk).Should().BeEmpty("the place's passage is in the page; the time's is bound by the hour rule");
        CharacterRegister.InventedPassages(invented with { PlaceProof = "Claire reste assise dans le fauteuil." }, OfficeTalk)
            .Should().Equal("Claire reste assise dans le fauteuil.");
        CharacterRegister.InventedPassages(new SceneUpdate(15, "minute", null, []), OfficeTalk).Should().BeEmpty("no passage, nothing invented");

        var reminded = AnalystPrompts.Scene("lieu : Bureau", "jours", false, ["Claire Morel"], [], null, ["Delorme consulte sa montre"]);
        reminded.Should().Contain("ta réponse précédente citait des passages qui ne sont pas dans la DERNIÈRE PAGE : « Delorme consulte sa montre ».");
    }

    [Fact]
    public void TheSceneAgent_WritesThePassageFirst()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new SceneUpdate(5, "minute", "Accueil", ["Inès"], "matin", "t", "p"));

        json.IndexOf("PlaceProof", StringComparison.Ordinal).Should().BeLessThan(json.IndexOf("\"Place\"", StringComparison.Ordinal));
        json.IndexOf("TimeProof", StringComparison.Ordinal).Should().BeLessThan(json.IndexOf("ElapsedAmount", StringComparison.Ordinal));
        AnalystPrompts.Scene("lieu : Accueil", "jours", false, [], []).Should().Contain("- « PlaceProof » : une phrase de la fin de la DERNIÈRE PAGE");
    }

    [Fact]
    public void TheSceneAgent_IsToldWhomItLeftOut_WhenAskedAgain()
    {
        var reminded = AnalystPrompts.Scene("lieu : Accueil", "jours", false, ["Claire Morel"], [], ["Paul Delorme", "Hugo Delorme"]);

        reminded.Should().Contain("ne les comptait pas présents : Paul Delorme, Hugo Delorme.")
            .And.Contain("La scène a pu changer de lieu depuis son début.");
        AnalystPrompts.Scene("lieu : Accueil", "jours", false, ["Claire Morel"], []).Should().NotContain("ATTENTION");
        reminded.Should().NotContain("Counters", "the counters have their own agent");
    }

    [Fact]
    public void TheCountersAgent_GetsTheRulesTheValues_AndWhatTheAuthorKnows()
    {
        var prompt = AnalystPrompts.Counters(
            [(new StoryCounter("Soupçons", 0, "+1 chaque fois que Delorme ment ou esquive", OnlyUp: true), 2)],
            [("Paul Delorme", "Il a fait disparaître le testament.")]);

        prompt.Should().Contain("- Soupçons = 2 — règle : +1 chaque fois que Delorme ment ou esquive (il ne baisse jamais)")
            .And.Contain("CE QUE L'AUTEUR SAIT ET QUE LA PAGE NE DIT PAS (pour reconnaître un mensonge ou une esquive ; tu ne le cites jamais) :")
            .And.Contain("- Paul Delorme : Il a fait disparaître le testament.")
            .And.Contain("une réponse évasive, un sujet détourné, une phrase interrompue ou un « je ne peux pas vous le dire » sont des esquives")
            .And.Contain("- « Passage » : une phrase de la page, recopiée mot pour mot ;\n- « Who » : le personnage dont il s'agit")
            .And.Contain("Le code fait le compte.");
    }
}
