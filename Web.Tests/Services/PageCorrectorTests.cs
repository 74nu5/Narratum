using FluentAssertions;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>The consistency agent's corrections, applied by the code (lot 10; decision Q15).</summary>
public sealed class PageCorrectorTests
{
    private const string Page =
        "Ilse retire ses gants et les pose sur la table. Elle s'approche de la carte, pieds nus sur la pierre froide.\n\n"
        + "« Tu es en retard », dit le Maître. Il ajuste ses lunettes.";

    private static Inconsistency Issue(string sentence, string correction, string reason = "fait établi")
        => new(sentence, reason, correction);

    [Fact]
    public void ACorrection_ReplacesItsSentence_AndIsNoted()
    {
        var outcome = PageCorrector.Apply(Page, [Issue(
            "Elle s'approche de la carte, pieds nus sur la pierre froide.",
            "Elle s'approche de la carte, ses bottes sur la pierre froide.",
            "Ilse porte des bottes de cuir (fiche)")]);

        outcome.Text.Should().Contain("Elle s'approche de la carte, ses bottes sur la pierre froide.").And.NotContain("pieds nus");
        outcome.Applied.Should().Equal(new PageCorrection(
            "Elle s'approche de la carte, pieds nus sur la pierre froide.",
            "Elle s'approche de la carte, ses bottes sur la pierre froide.",
            "Ilse porte des bottes de cuir (fiche)"));
        outcome.Rejected.Should().BeEmpty();
    }

    [Fact]
    public void ASentenceCopiedWithOtherQuotesAndApostrophes_IsStillFound()
    {
        var outcome = PageCorrector.Apply(Page, [Issue(
            "\"Tu es en retard\", dit le Maitre.",
            "« Tu es en avance », dit le Maître.")]);

        outcome.Text.Should().Contain("« Tu es en avance », dit le Maître. Il ajuste ses lunettes.");
        outcome.Applied.Single().Original.Should().Be("« Tu es en retard », dit le Maître.");
    }

    [Theory]
    [InlineData("Elle danse sur la lune.", "Elle danse sur le soleil.", "phrase introuvable")]
    [InlineData("Il ajuste ses lunettes.", "Il ajuste ses lunettes.", "ne change rien")]
    [InlineData("Il ajuste ses lunettes.", "", "pas de correction")]
    [InlineData("Il ajuste ses lunettes.", "Il ajuste ses lunettes, ses gants toujours aux mains.", "sans rien y corriger")]
    [InlineData("Il ajuste ses lunettes.", "Le vieil homme se lève brusquement, renverse sa chaise et quitte la salle en claquant la porte derrière lui.", "réécrit")]
    [InlineData("Ilse retire ses gants et les pose sur la table.", "Quelqu'un frappe trois coups secs contre le bois.", "réécrit")]
    public void ACorrectionThatIsNoFix_IsRefused_AndThePageKept(string sentence, string correction, string why)
    {
        var outcome = PageCorrector.Apply(Page, [Issue(sentence, correction)]);

        outcome.Text.Should().Be(Page);
        outcome.Applied.Should().BeEmpty();
        outcome.Rejected.Should().ContainSingle().Which.Should().Contain(why);
    }

    [Fact]
    public void ASentenceFoundTwice_IsNotGuessed()
    {
        const string page = "Il pleut. Elle attend. Il pleut.";

        PageCorrector.Apply(page, [Issue("Il pleut.", "Il neige.")]).Text.Should().Be(page);
    }

    [Fact]
    public void AtMostThreeCorrections_ForAPage()
    {
        const string page = "Un chat noir dort. Un chien brun aboie. Un merle jaune chante. Une souris grise court.";
        var outcome = PageCorrector.Apply(page,
        [
            Issue("Un chat noir dort.", "Un chat blanc dort."),
            Issue("Un chien brun aboie.", "Un chien blanc aboie."),
            Issue("Un merle jaune chante.", "Un merle noir chante."),
            Issue("Une souris grise court.", "Une souris blanche court."),
        ]);

        outcome.Applied.Should().HaveCount(PageCorrector.MaxCorrections);
        outcome.Text.Should().EndWith("Une souris grise court.");
        outcome.Rejected.Should().ContainSingle().Which.Should().Contain("plus de 3 corrections");
    }

    [Fact]
    public void Undo_PutsTheNarratorsSentenceBack_UnlessTheTextChangedSince()
    {
        var correction = new PageCorrection("Il ajuste ses lunettes.", "Il ajuste son monocle.", "le Maître porte un monocle");
        var corrected = Page.Replace("Il ajuste ses lunettes.", "Il ajuste son monocle.");

        PageCorrector.Undo(corrected, correction).Should().Be(Page);
        PageCorrector.Undo(Page, correction).Should().BeNull();
    }
}
