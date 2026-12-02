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
        new("Paul Delorme", "", "", "", [], Aliases: ["Maître Delorme", "Delorme"]),
        new("Antoine Vasseur", "", "", "", []),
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
    public void Jump_LeavesOutWhoTheDirectiveSaysIsNotThere()
    {
        // The live bench of 30/11/2026, page 8: Delorme « n'est pas encore arrivé », yet he was in the plan.
        var directive = AuthorDirective.From(
            "Le lendemain à 9 h, au cabinet : Claire entre dans le bureau, où Hugo l'attend seul ; Maître Delorme n'est pas encore arrivé.",
            DirectiveKind.Saut, new SceneJump(1410, "Bureau de Maître Delorme"));

        var plan = PagePlanner.Build(GenerationService.AutoContinueIntent, "Page.", directive, Office, Register, "Claire Morel");

        plan.Scene.Present.Should().Equal("Claire Morel", "Hugo Delorme");
    }

    [Theory]
    [InlineData("Toute cette page est la conversation entre Hélène et Claire : Claire demande qui était son père ; Hélène finit par avouer qu'il travaillait au cabinet Delorme, sans dire son nom.", new[] { "Claire Morel", "Hélène Morel" })]
    [InlineData("Claire relit le dossier Vasseur et l'acte de la succession Vasseur.", new[] { "Claire Morel" })]
    [InlineData("Claire parle avec Hélène sans Hugo.", new[] { "Claire Morel", "Hélène Morel" })]
    [InlineData("Claire attend dans le Bureau de Maître Delorme ; Hugo est parti.", new[] { "Claire Morel" })]
    [InlineData("Hugo et Maître Delorme se disputent devant Claire.", new[] { "Claire Morel", "Paul Delorme", "Hugo Delorme" })]
    public void ADirective_NamesThoseItBringsIn_NotThoseItQualifiesOrSaysAreAway(string text, string[] named)
        => PagePlanner.NamedIn(Register, text).Select(c => c.Name).Should().BeEquivalentTo(named);

    [Fact]
    public void Subject_ThatNamesAPlaceAfterSomeone_BringsNobodyIn()
    {
        // The live bench of 30/11/2026, page 6: « au cabinet Delorme » made Delorme ring at Claire's door.
        var flat = new SceneState(630, "Appartement de Claire", ["Claire Morel", "Hélène Morel"]);
        var plan = PagePlanner.Build(
            GenerationService.AutoContinueIntent, "Page.",
            AuthorDirective.From("Toute cette page est la conversation entre Hélène et Claire : Hélène finit par avouer qu'il travaillait au cabinet Delorme, sans dire son nom.", DirectiveKind.Sujet),
            flat, Register, "Claire Morel");

        plan.ArrivingAtStart.Should().BeEmpty();
        plan.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void TheNarratorsCopyOfTheDirective_IsTakenOffThePage()
    {
        const string Directive = "Le lendemain à 9 h, au cabinet : Claire entre dans le bureau.";

        const string Mine = "Le lendemain, j'entre dans le bureau.\n\nHugo se lève.";

        NarrativeCleanup.StripDirectiveEcho(Directive + "\n\nHugo se lève d'un bond.", " " + Directive + " ").Should().Be("Hugo se lève d'un bond.");
        NarrativeCleanup.StripDirectiveEcho(Mine, Directive).Should().Be(Mine);
        NarrativeCleanup.StripDirectiveEcho(Directive, Directive).Should().Be(Directive, "a page that is only the directive stays");
    }

    [Theory]
    [InlineData("Le soir même, à 20 h, Claire est rentrée chez elle.", DirectiveKind.Evenement, "Le soir même")]
    [InlineData("Trois jours plus tard, Hugo revient.", DirectiveKind.Sujet, "Trois jours plus tard")]
    [InlineData("Claire est de retour au cabinet.", DirectiveKind.Contexte, "de retour au cabinet")]
    public void ADirectiveNamingAnotherMomentOrPlace_ButNoJump_IsWarned(string text, DirectiveKind kind, string cue)
        => PagePlanner.Build("Agir", "Page.", AuthorDirective.From(text, kind), Office, Register, "Claire Morel").Warnings
            .Should().Contain(w => w.Contains($"« {cue} »") && w.Contains("choisir « Saut »"));

    [Fact]
    public void ADirectiveOfTheSameMomentAndPlace_OrAJump_IsNotWarnedForIt()
    {
        PagePlanner.Build("Agir", "Page.", AuthorDirective.From("Un orage éclate.", DirectiveKind.Evenement), Office, Register, "Claire Morel")
            .Warnings.Should().BeEmpty();
        PagePlanner.Build("Agir", "Page.", AuthorDirective.From("Le soir même.", DirectiveKind.Saut, new SceneJump(630, null)), Office, Register, "Claire Morel")
            .Warnings.Should().BeEmpty();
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

    [Theory]
    [InlineData("oui", DirectiveVerdict.Suivie, null)]
    [InlineData(" En partie. ", DirectiveVerdict.EnPartie, "Hélène arrive, mais la page finit au bureau.")]
    [InlineData("non", DirectiveVerdict.NonSuivie, "Hélène arrive, mais la page finit au bureau.")]
    public void TheDirectiveCheck_ReadsTheAgentsAnswer(string answer, DirectiveVerdict verdict, string? note)
        => DirectiveCheck.Read(answer, "Hélène arrive, mais la page finit au bureau.").Should().Be(new DirectiveCheck(verdict, note));

    [Fact]
    public void TheDirectiveCheck_IgnoresWhatItCannotRead_AndTravelsWithTheStoredPlan()
    {
        DirectiveCheck.Read("peut-être", "…").Should().BeNull();
        DirectiveCheck.Read(null, null).Should().BeNull();

        var checkedDirective = new AuthorDirective("Le soir même.", DirectiveKind.Saut, new SceneJump(630, null), new DirectiveCheck(DirectiveVerdict.NonSuivie, "La page reste au bureau."));
        AuthorDirective.Load(checkedDirective.Text, checkedDirective.SerializePlan()).Should().Be(checkedDirective);
    }

    [Fact]
    public void TheConsistencyTrace_SaysWhetherTheDirectiveWasFollowed()
    {
        var report = new ConsistencyReport([], "en partie", "La conversation est interrompue par Hugo.");

        GenerationService.DescribeConsistency(report, PageCorrector.Apply("Page.", [], null)).Should().Be(
            "Aucune incohérence.\nConsigne suivie en partie ≈ : La conversation est interrompue par Hugo.");
    }

    [Fact]
    public void TheConsistencyAgent_IsAskedAboutTheDirective_OnlyWhenThereIsOne()
    {
        AnalystPrompts.Consistency([], "Toute cette page est la conversation.").Should().Contain("« DirectiveFollowed »");
        AnalystPrompts.Consistency([], null).Should().NotContain("DirectiveFollowed");
    }

    [Fact]
    public void ContinuingAlone_IsNoOrderOfThePlayer_ForTheAnalysts()
    {
        // Audit C16: the analysts read « Poursuis naturellement… » as what the player asked.
        AnalystPrompts.PageContext(null, null, GenerationService.AutoContinueIntent, "Page.").Should()
            .Contain("(aucun choix : le joueur laisse l'histoire continuer d'elle-même)")
            .And.NotContain(GenerationService.AutoContinueIntent);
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

    [Fact]
    public void AJumpThePageDidNotTake_IsNotFollowed_ByTheCode()
    {
        // The live bench of 02/12/2026 (page 5): « le soir, chez Claire » written as the office scene going on.
        var jump = AuthorDirective.From("Le soir même, chez Claire.", DirectiveKind.Saut, new SceneJump(600, "Appartement de Claire"))!;

        var check = jump.JumpNotTaken("Bureau de Maître Delorme", "bureau de maître delorme");
        check!.Verdict.Should().Be(DirectiveVerdict.NonSuivie);
        check.Note.Should().Contain("et non à « Appartement de Claire » (relevé du code)");
        jump.JumpNotTaken("Bureau de Maître Delorme", "Appartement de Claire").Should().BeNull();
        jump.JumpNotTaken("Bureau de Maître Delorme", "Accueil du cabinet").Should().BeNull("it may have started there and moved on");
        AuthorDirective.From("Claire parle à Hélène.", DirectiveKind.Sujet)!.JumpNotTaken("Bureau", "Bureau").Should().BeNull();
    }
}
