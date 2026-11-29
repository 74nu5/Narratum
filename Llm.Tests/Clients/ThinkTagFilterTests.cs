using FluentAssertions;
using Narratum.Llm.Clients;
using Xunit;

namespace Narratum.Llm.Tests.Clients;

/// <summary>A reasoning block must never reach the reader, however the stream cuts it.</summary>
public sealed class ThinkTagFilterTests
{
    [Fact]
    public void Strip_RemovesALeadingReasoningBlock()
        => ThinkTagFilter.Strip("<think>Je réfléchis…</think>\n\nLivia ouvre la porte.")
            .Should().Be("Livia ouvre la porte.");

    [Fact]
    public void Strip_LeavesPlainTextAlone()
        => ThinkTagFilter.Strip("Livia ouvre la porte.").Should().Be("Livia ouvre la porte.");

    [Fact]
    public void Strip_DropsAnUnclosedBlock()
        => ThinkTagFilter.Strip("Avant.<think>pensée jamais close").Should().Be("Avant.");

    [Fact]
    public void Stream_HandlesTagsSplitAcrossChunks()
    {
        var filter = new ThinkTagFilter();
        string[] chunks = ["<thi", "nk>raisonnement ", "caché</th", "ink>Livia ", "ouvre la ", "porte."];

        var visible = string.Concat(chunks.Select(filter.Push)) + filter.Flush();

        visible.Should().Be("Livia ouvre la porte.");
    }

    [Fact]
    public void Stream_DoesNotHoldBackOrdinaryText()
    {
        // A "<" that turns out not to start a tag must still come through.
        var filter = new ThinkTagFilter();

        var first = filter.Push("Il hésita <");
        var second = filter.Push("3 fois.");

        (first + second + filter.Flush()).Should().Be("Il hésita <3 fois.");
    }
}
