using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Narratum.Web.Services.Prompting;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// The page's plan and the directive's kinds (étape 2 of « conception-prompts »). Seen in the test of
/// 30/11/2026: given with « même lieu, même instant », a jump to the evening was ignored twice; given
/// as « an event to weave in », a page-long conversation turned into a visit.
/// </summary>
public sealed class PagePlanTests
{
    private static readonly SceneSettings Calendar = new(SceneSettings.CalendarMode, StartDateTime: new DateTime(2026, 11, 16, 9, 30, 0), StartPlace: "Bureau");

    private static readonly IReadOnlyList<CharacterProfile> Register =
    [
        new("Claire Morel", "", "", "", []),
        new("Paul Delorme", "", "", "", [], Aliases: ["Maître Delorme"]),
        new("Hugo Delorme", "", "", "", []),
        new("Hélène Morel", "", "", "", []),
    ];

    private static readonly SceneState Office = new(160, "Bureau", ["Claire Morel", "Paul Delorme", "Hugo Delorme"]);

    [Fact]
    public void Jump_MovesTheSceneBeforeThePage_WithThePlayedCharacterAndThoseItNames()
    {
        var directive = AuthorDirective.From(
            "Le soir même, Claire est rentrée chez elle. Sa mère, Hélène, arrive à l'improviste.",
            DirectiveKind.Saut,
            new SceneJump(StoryClock.ElapsedAt(Calendar, new DateTime(2026, 11, 16, 20, 0, 0)), "Appartement de Claire"));

        var plan = PagePlanner.Build(GenerationService.AutoContinueIntent, "Page précédente.", directive, Office, Register, "Claire Morel");

        plan.Jumped.Should().BeTrue();
        plan.Scene.ElapsedMinutes.Should().Be(630);
        plan.Scene.Place.Should().Be("Appartement de Claire");
        plan.Scene.Present.Should().Equal("Claire Morel", "Hélène Morel");
        plan.Warnings.Should().BeEmpty();
        CharacterRegister.DescribeScene(Calendar, plan.Scene).Should().Be(
            "moment : lundi 16 novembre 2026, 20 h 00 · lieu : Appartement de Claire · présents : Claire Morel, Hélène Morel");
    }

    [Fact]
    public void Jump_NeverMovesTheClockBack()
    {
        var directive = AuthorDirective.From("Un peu plus tôt.", DirectiveKind.Saut, new SceneJump(10, null));

        var plan = PagePlanner.Build("Agir", "Page.", directive, Office, Register, "Claire Morel");

        plan.Scene.ElapsedMinutes.Should().Be(160);
        plan.Scene.Place.Should().Be("Bureau");
        plan.Warnings.Should().ContainSingle().Which.Should().Contain("ne recule pas");
    }

    [Fact]
    public void JumpWithoutWhenOrWhere_IsWarned()
    {
        var plan = PagePlanner.Build("Agir", "Page.", AuthorDirective.From("Plus tard.", DirectiveKind.Saut, new SceneJump(null, " ")), Office, Register, "Claire Morel");

        plan.Directive!.Jump.Should().BeNull("an empty jump is no jump");
        plan.Warnings.Should().ContainSingle().Which.Should().Contain("sans moment ni lieu");
    }

    [Fact]
    public void Subject_NamingSomeoneAbsent_MakesThemArriveFirst()
    {
        var plan = PagePlanner.Build(
            GenerationService.AutoContinueIntent, "Page.",
            AuthorDirective.From("Toute cette page est la conversation entre Hélène et Claire.", DirectiveKind.Sujet),
            Office, Register, "Claire Morel");

        plan.ArrivingAtStart.Should().Equal("Hélène Morel");
        plan.Warnings.Should().ContainSingle().Which.Should().Contain("Hélène Morel n'est pas dans la scène");
        plan.Jumped.Should().BeFalse();
    }

    [Fact]
    public void ContinuingAlone_NeedsAPreviousPage()
    {
        PagePlanner.Build(GenerationService.AutoContinueIntent, "Page.", null, Office, Register, null).Continues.Should().BeTrue();
        PagePlanner.Build(GenerationService.AutoContinueIntent, " ", null, Office, Register, null).Continues.Should().BeFalse();
        PagePlanner.Build("Ouvrir la porte", "Page.", null, Office, Register, null).Continues.Should().BeFalse();
    }

    [Fact]
    public void Directive_RoundTripsThroughItsStoredPlan()
    {
        var directive = AuthorDirective.From("  Le lendemain.  ", DirectiveKind.Saut, new SceneJump(1410, "Bureau"))!;

        var loaded = AuthorDirective.Load(directive.Text, directive.SerializePlan());

        loaded.Should().Be(directive);
        loaded!.Text.Should().Be("Le lendemain.");
        AuthorDirective.Load("Un orage.", null).Should().Be(new AuthorDirective("Un orage."), "an older page's directive is an event");
        AuthorDirective.Load("Un orage.", "{pas du json").Should().Be(new AuthorDirective("Un orage."));
        AuthorDirective.Load(" ", directive.SerializePlan()).Should().BeNull();
    }

    [Fact]
    public void Clock_ReadsDatesAndMoments()
    {
        StoryClock.ElapsedAt(Calendar, new DateTime(2026, 11, 17, 9, 0, 0)).Should().Be(1410);
        StoryClock.ElapsedAt(Calendar, new DateTime(2026, 11, 1)).Should().Be(0, "never before the start");
        StoryClock.DateAt(Calendar, 630).Should().Be(new DateTime(2026, 11, 16, 20, 0, 0));

        var days = new SceneSettings(StartMoment: "matin");
        StoryClock.ElapsedAt(days, 2, "soir").Should().Be(StoryClock.ElapsedAt(days, 1, "matin") + (1440 + (18 - 8) * 60));
        StoryClock.DayAndMoment(days, StoryClock.ElapsedAt(days, 2, "soir")).Should().Be((2, "soir"));
        StoryClock.Describe(days, StoryClock.ElapsedAt(days, 3, "nuit")).Should().Be("Jour 3, nuit");
    }

    [Theory]
    [InlineData("evenement", "ÉVÉNEMENT À FAIRE ARRIVER DANS CETTE PAGE", true)]
    [InlineData("contexte", "CONTEXTE À RESPECTER JUSQU'À NOUVEL ORDRE", true)]
    [InlineData("sujet", "SUJET IMPOSÉ DE CETTE PAGE", false)]
    [InlineData("saut", "CHANGEMENT DE SCÈNE VOULU PAR L'AUTEUR", false)]
    public void EachKind_HasItsWording_AndNoContradictoryOrder(string kind, string heading, bool sameInstant)
    {
        var user = Narrator(kind, continues: true)[1].Text;

        user.Should().Contain(heading);
        user.Contains("même lieu, même instant", StringComparison.Ordinal).Should().Be(sameInstant);
        user.Should().NotContain("un événement à intégrer au récit", "the old directive heading is gone");
        user.Should().Contain("EN CAS DE CONFLIT ENTRE CES CONSIGNES");
        user.Should().EndWith(NarratorNotes.Reminder);
    }

    [Fact]
    public void Jump_KeepsThePreviousEndingForMemoryOnly_AndCarriesThePlayersChoice()
    {
        var user = Narrator("saut", continues: false)[1].Text;

        user.Should().Contain("Pour mémoire seulement (ne la continue pas), la page 4 s'est terminée ainsi :");
        user.Should().Contain("Dans cette nouvelle scène, le joueur a choisi : « Ouvrir la fenêtre ».");
        user.Should().NotContain("CE QUE LE JOUEUR A CHOISI POUR CETTE PAGE");
        user.Should().Contain("ÉTAT DE LA SCÈNE AU DÉBUT DE CETTE PAGE");
    }

    [Fact]
    public void ContinuingAlone_LetsThePlayedCharacterActWithoutDeciding()
    {
        Narrator(null, continues: true)[1].Text.Should().Contain(
            "Claire Morel agit et parle selon sa personnalité, sans prendre de décision importante à la place du joueur.");
    }

    private static IReadOnlyList<Microsoft.Extensions.AI.ChatMessage> Narrator(string? kind, bool continues)
        => PromptTemplates.Messages("narrateur/page", new()
        {
            ["monde"] = "Le Cabinet Delorme",
            ["memoire"] = "PAGES RÉCENTES : …",
            ["scene"] = "moment : lundi · lieu : Bureau",
            ["sceneAuDebut"] = kind == "saut",
            ["continuer"] = continues,
            ["pagePrecedente"] = 4,
            ["ancrage"] = "Fin de la page 4.",
            ["action"] = "Ouvrir la fenêtre",
            ["joue"] = "Claire Morel",
            ["consigne"] = kind is null ? string.Empty : "La consigne.",
            ["typeConsigne"] = kind ?? string.Empty,
            ["consigneNotes"] = NarratorNotes.Instruction,
            ["rappelNotes"] = NarratorNotes.Reminder,
            ["francais"] = AnalystPrompts.FrenchOnly,
        });
}
