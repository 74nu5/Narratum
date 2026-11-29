using System.Text;

namespace Narratum.Web.Services;

/// <summary>
/// Watches the narrator's stream for a degenerate loop — the same run of words repeated back to
/// back (« la lumière, l'aube, le pont, la loi, la lumière, l'aube, le pont, la loi… ») — so the
/// stream can be cut instead of running to the token cap.
/// <para>
/// A run of 6 to 40 words must come back 3 times in a row; a shorter run (3 to 5 words) 4 times,
/// because a short phrase said three times can be a deliberate effect. Words are compared
/// without case or punctuation.
/// </para>
/// </summary>
public sealed class RepetitionLoopDetector
{
    private const int MinPeriod = 3;
    private const int ShortPeriod = 6;
    private const int MaxPeriod = 40;

    private readonly StringBuilder text = new();
    private readonly List<(string Word, int Start)> words = [];
    private int scanFrom;

    /// <summary>True once a loop has been found; later fragments are ignored.</summary>
    public bool LoopDetected { get; private set; }

    /// <summary>Where the repetition starts in the text (its second occurrence), or -1.</summary>
    public int LoopStart { get; private set; } = -1;

    /// <summary>Feeds the next fragment; returns true as soon as the text loops.</summary>
    public bool Append(string chunk)
    {
        if (this.LoopDetected)
            return true;

        this.text.Append(chunk);
        this.ReadCompleteWords();
        return this.LoopDetected;
    }

    /// <summary>
    /// The text worth keeping: everything before the loop, cut back to the last complete sentence.
    /// The whole text when no loop was found.
    /// </summary>
    public string KeptText()
    {
        var all = this.text.ToString();
        if (!this.LoopDetected)
            return all;

        var head = all[..this.LoopStart];
        var lastStop = head.LastIndexOfAny(['.', '!', '?', '…']);
        var kept = lastStop >= 0 ? head[..(lastStop + 1)] : head;
        return kept.TrimEnd();
    }

    /// <summary>Reads the words completed since last time; a word cut by the fragment waits.</summary>
    private void ReadCompleteWords()
    {
        var i = this.scanFrom;
        while (i < this.text.Length)
        {
            while (i < this.text.Length && !IsWordChar(this.text[i]))
                i++;

            if (i >= this.text.Length)
                break;

            var start = i;
            while (i < this.text.Length && IsWordChar(this.text[i]))
                i++;

            if (i >= this.text.Length)
            {
                // The fragment may have cut this word: read it again with the next one.
                this.scanFrom = start;
                return;
            }

            this.words.Add((this.text.ToString(start, i - start).ToLowerInvariant(), start));
            if (this.EndsWithLoop())
                return;
        }

        this.scanFrom = i;
    }

    private bool EndsWithLoop()
    {
        var count = this.words.Count;
        for (var period = MinPeriod; period <= MaxPeriod; period++)
        {
            var repetitions = period < ShortPeriod ? 4 : 3;
            if (count < period * repetitions)
                continue;

            if (this.IsRepeated(count, period, repetitions))
            {
                this.LoopDetected = true;
                this.LoopStart = this.words[count - (period * (repetitions - 1))].Start;
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the last <paramref name="repetitions"/> blocks of <paramref name="period"/> words are identical.</summary>
    private bool IsRepeated(int count, int period, int repetitions)
    {
        var first = count - (period * repetitions);
        for (var block = 1; block < repetitions; block++)
        {
            for (var offset = 0; offset < period; offset++)
            {
                if (!string.Equals(this.words[first + offset].Word, this.words[first + (block * period) + offset].Word, StringComparison.Ordinal))
                    return false;
            }
        }

        return true;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '\'' or '’' or '-';
}
