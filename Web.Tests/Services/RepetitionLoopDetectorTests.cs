using FluentAssertions;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>Anti-loop guard of the narrator's stream (task 1.4, decision D3).</summary>
public sealed class RepetitionLoopDetectorTests
{
    private const string Prose =
        "Elara poussa la porte de la tour. Le vent froid s'engouffra dans l'escalier et fit trembler la flamme de sa lanterne. "
        + "Elle monta lentement, une marche après l'autre, en comptant ses pas comme le lui avait appris son père. "
        + "Au sommet, la pièce était vide, à l'exception d'une table couverte de cartes jaunies.";

    [Fact]
    public void Append_NormalProse_NeverDetectsALoop()
    {
        var detector = new RepetitionLoopDetector();

        foreach (var chunk in Chunk(Prose + " ", 7))
            detector.Append(chunk).Should().BeFalse();

        detector.LoopDetected.Should().BeFalse();
        detector.KeptText().Should().Be(Prose + " ");
    }

    [Fact]
    public void Append_BlockOfSevenWordsRepeatedThreeTimes_DetectsTheLoop()
    {
        var detector = new RepetitionLoopDetector();
        var loop = string.Concat(Enumerable.Repeat("la lumière, l'aube, le pont, la loi, ", 3));

        var detected = Feed(detector, "Elle leva les yeux. " + loop + "et puis ");

        detected.Should().BeTrue();
        detector.LoopDetected.Should().BeTrue();
    }

    [Fact]
    public void Append_ShortPhraseRepeatedThreeTimes_IsAllowedAsAStylisticEffect()
    {
        var detector = new RepetitionLoopDetector();

        var detected = Feed(detector, "Elle murmura : plus jamais ça, plus jamais ça, plus jamais ça. Puis elle se tut. ");

        detected.Should().BeFalse();
    }

    [Fact]
    public void Append_ShortPhraseRepeatedFourTimes_DetectsTheLoop()
    {
        var detector = new RepetitionLoopDetector();

        var detected = Feed(detector, "Elle murmura : plus jamais ça, plus jamais ça, plus jamais ça, plus jamais ça, encore ");

        detected.Should().BeTrue();
    }

    [Fact]
    public void Append_IgnoresCaseAndPunctuationBetweenRepetitions()
    {
        var detector = new RepetitionLoopDetector();

        var detected = Feed(detector,
            "Le pont tremblait sous ses pieds nus. LE PONT TREMBLAIT SOUS SES PIEDS NUS ! le pont tremblait sous ses pieds nus… et ");

        detected.Should().BeTrue();
    }

    [Fact]
    public void Append_WordsCutAcrossFragments_StillDetectsTheLoop()
    {
        var detector = new RepetitionLoopDetector();
        var text = "Avant. " + string.Concat(Enumerable.Repeat("la lumière, l'aube, le pont, la loi, ", 3)) + "fin ";

        // Two-character fragments cut almost every word in half.
        var detected = false;
        foreach (var chunk in Chunk(text, 2))
            detected |= detector.Append(chunk);

        detected.Should().BeTrue();
    }

    [Fact]
    public void KeptText_AfterALoop_KeepsTheTextUpToTheLastFullSentenceBeforeIt()
    {
        var detector = new RepetitionLoopDetector();
        var loop = string.Concat(Enumerable.Repeat("la lumière, l'aube, le pont, la loi, ", 4));

        Feed(detector, "Elle leva les yeux vers le ciel. Tout se brouilla : " + loop);

        detector.KeptText().Should().Be("Elle leva les yeux vers le ciel.");
    }

    [Fact]
    public void Append_AfterALoop_IgnoresLaterFragments()
    {
        var detector = new RepetitionLoopDetector();
        Feed(detector, "Début. " + string.Concat(Enumerable.Repeat("un deux trois quatre cinq six ", 3)) + "x ");
        var kept = detector.KeptText();

        detector.Append("Une suite qui n'a plus d'importance. ").Should().BeTrue();

        detector.KeptText().Should().Be(kept);
    }

    private static bool Feed(RepetitionLoopDetector detector, string text)
    {
        var detected = false;
        foreach (var chunk in Chunk(text, 5))
            detected |= detector.Append(chunk);
        return detected;
    }

    private static IEnumerable<string> Chunk(string text, int size)
    {
        for (var i = 0; i < text.Length; i += size)
            yield return text.Substring(i, Math.Min(size, text.Length - i));
    }
}
