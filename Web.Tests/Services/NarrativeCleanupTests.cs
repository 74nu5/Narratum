using FluentAssertions;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>The narrator's stray Markdown titles never reach a saved page.</summary>
public sealed class NarrativeCleanupTests
{
    [Fact]
    public void LeadingHeading_IsDropped()
        => NarrativeCleanup.StripLeadingHeadings("# Le Pont des Verriers — Page 2\n\nLivia saisit la structure.")
            .Should().Be("Livia saisit la structure.");

    [Fact]
    public void SeveralHeadingsAndWindowsLineEnds_AreDropped()
        => NarrativeCleanup.StripLeadingHeadings("# Titre\r\n## Chapitre 3\r\n\r\nLe verre attend.\r\nSon souffle.")
            .Should().Be("Le verre attend.\nSon souffle.");

    [Fact]
    public void TextWithoutHeading_IsUntouched()
        => NarrativeCleanup.StripLeadingHeadings("Livia approche.\n\n# Ce dièse-là reste.")
            .Should().Be("Livia approche.\n\n# Ce dièse-là reste.");

    [Theory]
    [InlineData("Elle rugit. Les bâtiments se", "Elle rugit.")]
    [InlineData("« Reste près de moi. » Il pousse la porte et", "« Reste près de moi. »")]
    [InlineData("Puis elle saute !", "Puis elle saute !")]
    public void TrimToLastSentence_DropsTheUnfinishedEnd(string text, string expected)
        => NarrativeCleanup.TrimToLastSentence(text).Should().Be(expected);

    [Fact]
    public void TrimToLastSentence_WithoutAnySentence_GivesNothing()
        => NarrativeCleanup.TrimToLastSentence("Les bâtiments se").Should().BeNull();

    [Fact]
    public void OnlyHeadings_KeepsTheText()
        => NarrativeCleanup.StripLeadingHeadings("# Titre seul").Should().Be("# Titre seul");

    [Fact]
    public void Ending_OfAShortPage_IsTheWholePageOnOneLine()
        => NarrativeCleanup.Ending("Elle a réussi.\n\nPuis tout se fissure.", 300)
            .Should().Be("Elle a réussi. Puis tout se fissure.");

    [Fact]
    public void Ending_OfALongPage_StartsAtASentence()
    {
        var page = string.Concat(Enumerable.Repeat("Le verre chante sous ses doigts. ", 20)) + "Il avait échoué parce qu'il avait tenté seul.";

        var ending = NarrativeCleanup.Ending(page, 80);

        ending.Should().EndWith("Il avait échoué parce qu'il avait tenté seul.");
        ending.Should().StartWith("Le verre chante", "the anchor starts on a whole sentence");
        ending.Length.Should().BeLessThanOrEqualTo(80);
    }

    [Fact]
    public void Ending_KeepsAClosingQuoteWithItsSentence()
        => NarrativeCleanup.Ending("xxxxxxxx « Trop tard. » Elle recule. Le lac gronde.", 40)
            .Should().Be("Elle recule. Le lac gronde.");

    [Fact]
    public void Ending_WithoutAnySentenceBreak_IsMarkedAsCut()
        => NarrativeCleanup.Ending(new string('a', 50), 10).Should().Be("…aaaaaaaaaa");
}
