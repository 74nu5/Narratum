using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>The narrator's own hidden notes after its page (lot 9; decision Q14).</summary>
public sealed class NarratorNotesTests
{
    private static (string Shown, NotesSplitter Splitter) Stream(params string[] chunks)
    {
        var splitter = new NotesSplitter();
        var shown = string.Concat(chunks.Select(splitter.Append)) + splitter.Flush();
        return (shown, splitter);
    }

    [Fact]
    public void TheStream_StopsAtTheSeparator_EvenSplitAcrossChunks()
    {
        var (shown, splitter) = Stream(
            "Ilse referme la carte.\n\n", "==", "= NOTES CA", "CHÉES ===\n", "- Le Maître a dessiné la porte lui-même.\n",
            "- révélé : la carte change la nuit.");

        shown.Should().Be("Ilse referme la carte.\n\n");
        splitter.Found.Should().BeTrue();
        splitter.Page.Should().Be("Ilse referme la carte.\n\n");
        NarratorNotes.Parse(splitter.Notes).Should().Equal(
            new StorySecret("Le Maître a dessiné la porte lui-même.", "plot", false),
            new StorySecret("la carte change la nuit.", "plot", true));
    }

    [Theory]
    [InlineData("**Notes cachées**\n")]
    [InlineData("--- notes cachees ---\n")]
    [InlineData("NOTES CACHÉES :\n")]
    [InlineData("=== NOTES CACHÉS ===\n")]
    [InlineData("=== Note cachée ===\n")]
    public void TheSeparator_MayBeDecoratedOtherwise(string separator)
    {
        var (shown, splitter) = Stream("Fin de la page.\n", separator, "- Une note secrète importante.");

        shown.Should().Be("Fin de la page.\n");
        splitter.Found.Should().BeTrue();
        NarratorNotes.Parse(splitter.Notes).Should().ContainSingle();
    }

    [Fact]
    public void ScenesBreaks_AndProse_PassThrough()
    {
        var text = "Nous partons.\n***\nNoé rit. Elle garde ses notes cachées dans sa manche.\n---\nFin.";
        var (shown, splitter) = Stream([.. text.Select(c => c.ToString())]);

        shown.Should().Be(text);
        splitter.Found.Should().BeFalse();
        splitter.Page.Should().Be(text);
    }

    [Fact]
    public void TheOlderForm_CopiedFromTheContext_IsASeparatorToo()
    {
        // Seen live on 29/11/2026: the narrator wrote its notes as the context showed earlier ones.
        var (shown, splitter) = Stream(
            "Ilse descend.\n", "(En secret, à ne pas révéler : L'escalier mène aux Archives profondes ; ",
            "La lueur bleutée est l'âme de la tour.)\n");

        shown.Should().Be("Ilse descend.\n");
        NarratorNotes.Parse(splitter.Notes).Select(s => s.Content).Should().Equal(
            "L'escalier mène aux Archives profondes", "La lueur bleutée est l'âme de la tour.");
    }

    [Fact]
    public void ProseOpeningOnEnSecret_IsNoSeparator()
    {
        var text = "En secret, elle garde la clé.\n(Elle sourit.)";
        var (shown, splitter) = Stream([.. text.Select(c => c.ToString())]);

        shown.Should().Be(text);
        splitter.Found.Should().BeFalse();
    }

    [Fact]
    public void Parse_KeepsTwoNotes_WithoutTheirMarks()
        => NarratorNotes.Parse("1. Première note cachée.\n2) Deuxième note cachée.\n• Troisième note cachée.\n- Quatrième note cachée.\n\n- court")
            .Select(s => s.Content).Should().Equal("Première note cachée.", "Deuxième note cachée.");

    [Fact]
    public void SplitInline_CatchesADecoratedSeparatorInsideALine_ButNotProse()
    {
        NarratorNotes.SplitInline("Elle sourit. === NOTES CACHÉES ===\n- Le Maître ment depuis le début.")
            .Should().Be(("Elle sourit.", "- Le Maître ment depuis le début."));
        NarratorNotes.SplitInline("Elle relit ses notes cachées sous la lampe.").Should().BeNull();
    }
}
