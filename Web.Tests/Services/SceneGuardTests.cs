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
            .And.Contain("une réponse évasive, un sujet détourné ou un « je ne peux pas vous le dire » comptent comme une esquive");
    }
}
