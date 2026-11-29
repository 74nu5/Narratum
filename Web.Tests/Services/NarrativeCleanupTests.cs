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

    [Fact]
    public void OnlyHeadings_KeepsTheText()
        => NarrativeCleanup.StripLeadingHeadings("# Titre seul").Should().Be("# Titre seul");
}
