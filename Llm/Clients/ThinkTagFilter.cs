namespace Narratum.Llm.Clients;

/// <summary>
/// Removes <c>&lt;think&gt;…&lt;/think&gt;</c> reasoning blocks that some models (Qwen3 and kin) leave in
/// the text when the server doesn't split reasoning out. Works chunk by chunk, so a tag cut in
/// half across two streamed fragments is still recognised and never reaches the reader.
/// </summary>
public sealed class ThinkTagFilter
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private string pending = string.Empty;
    private bool insideThink;

    /// <summary>Strips every reasoning block from a complete text.</summary>
    public static string Strip(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("<think", StringComparison.OrdinalIgnoreCase) < 0)
            return text ?? string.Empty;

        var filter = new ThinkTagFilter();
        return (filter.Push(text) + filter.Flush()).TrimStart();
    }

    /// <summary>Feeds the next fragment; returns the part that is safe to show.</summary>
    public string Push(string chunk)
    {
        this.pending += chunk;
        var visible = new System.Text.StringBuilder();

        while (this.pending.Length > 0)
        {
            if (!this.insideThink)
            {
                var open = this.pending.IndexOf(OpenTag, StringComparison.OrdinalIgnoreCase);
                if (open >= 0)
                {
                    visible.Append(this.pending, 0, open);
                    this.pending = this.pending[(open + OpenTag.Length)..];
                    this.insideThink = true;
                    continue;
                }

                // Hold back a tail that could be the start of "<think>" split across fragments.
                var hold = PartialTagSuffix(this.pending, OpenTag);
                visible.Append(this.pending, 0, this.pending.Length - hold);
                this.pending = this.pending[^hold..];
                break;
            }

            var close = this.pending.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
            if (close >= 0)
            {
                this.pending = this.pending[(close + CloseTag.Length)..].TrimStart();
                this.insideThink = false;
                continue;
            }

            // Inside a reasoning block: discard, keeping only a possible partial closing tag.
            var keep = PartialTagSuffix(this.pending, CloseTag);
            this.pending = this.pending[^keep..];
            break;
        }

        return visible.ToString();
    }

    /// <summary>End of stream: releases held-back text, unless it belongs to an unclosed block.</summary>
    public string Flush()
    {
        var rest = this.insideThink ? string.Empty : this.pending;
        this.pending = string.Empty;
        return rest;
    }

    /// <summary>Length of the longest suffix of <paramref name="text"/> that starts <paramref name="tag"/>.</summary>
    private static int PartialTagSuffix(string text, string tag)
    {
        for (var length = Math.Min(tag.Length - 1, text.Length); length > 0; length--)
        {
            if (text.AsSpan(text.Length - length).Equals(tag.AsSpan(0, length), StringComparison.OrdinalIgnoreCase))
                return length;
        }

        return 0;
    }
}
