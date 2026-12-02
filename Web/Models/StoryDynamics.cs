using System.Text.Json;

namespace Narratum.Web.Models;

/// <summary>
/// How a universe's story moves (P3 of the prompt audit): its pace, and the counters the code keeps.
/// Seen in the test of 30/11/2026: « une tension et un intérêt qui montent » on every page, with
/// notes that each prepared a twist, made the story escalate page after page; and a counter the
/// narrator was told to write on the last line was missing on six pages out of ten.
/// </summary>
/// <param name="Pace">« lent », « moyen » or « rapide »; null reads as « moyen ».</param>
/// <param name="Counters">The counters the code keeps from page to page.</param>
public sealed record StoryDynamics(string? Pace = null, IReadOnlyList<StoryCounter>? Counters = null)
{
    /// <summary>The slow pace: a scene takes its time, one step forward per page at most.</summary>
    public const string Slow = "lent";

    /// <summary>The default pace: one step per page, no forced twist.</summary>
    public const string Medium = "moyen";

    /// <summary>The fast pace: a clear step or a new tension on every page.</summary>
    public const string Fast = "rapide";

    /// <summary>The pace as the templates read it: one of the three, « moyen » by default.</summary>
    public string PaceOrDefault => this.Pace is Slow or Fast ? this.Pace : Medium;

    /// <summary>The counters that have a name.</summary>
    public IReadOnlyList<StoryCounter> NamedCounters => [.. (this.Counters ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name))];

    /// <summary>The pace of a world that may have no dynamics: « moyen » by default.</summary>
    public static string PaceOf(StoryDynamics? dynamics) => dynamics?.PaceOrDefault ?? Medium;

    /// <summary>The stored form, or null when there is nothing to store.</summary>
    public string? Serialize()
        => this.Pace is null && this.NamedCounters.Count == 0 ? null : JsonSerializer.Serialize(this with { Counters = this.NamedCounters });

    /// <summary>A universe's dynamics; null when it has none or they no longer read.</summary>
    public static StoryDynamics? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<StoryDynamics>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A universe's dynamics while they are edited.</summary>
public sealed class StoryDynamicsDraft
{
    /// <summary>Gets or sets the pace.</summary>
    public string Pace { get; set; } = StoryDynamics.Medium;

    /// <summary>Gets the counters being edited.</summary>
    public List<CounterDraft> Counters { get; } = [];

    /// <summary>The draft of a universe's dynamics.</summary>
    public static StoryDynamicsDraft From(StoryDynamics? dynamics)
    {
        var draft = new StoryDynamicsDraft { Pace = StoryDynamics.PaceOf(dynamics) };
        draft.Counters.AddRange((dynamics?.NamedCounters ?? []).Select(c => new CounterDraft
        {
            Name = c.Name,
            Start = c.Start,
            Rule = c.Rule ?? string.Empty,
            OnlyUp = c.OnlyUp,
        }));
        return draft;
    }

    /// <summary>The dynamics to save: nameless counters are dropped; null when there is nothing to keep.</summary>
    public StoryDynamics? ToDynamics()
    {
        var counters = this.Counters
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .Select(c => new StoryCounter(c.Name.Trim(), c.Start, string.IsNullOrWhiteSpace(c.Rule) ? null : c.Rule.Trim(), c.OnlyUp))
            .ToList();
        return this.Pace == StoryDynamics.Medium && counters.Count == 0
            ? null
            : new StoryDynamics(this.Pace, counters.Count > 0 ? counters : null);
    }
}

/// <summary>A counter while it is edited.</summary>
public sealed class CounterDraft
{
    /// <summary>Gets or sets what it counts.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets its starting value.</summary>
    public int Start { get; set; }

    /// <summary>Gets or sets when it changes.</summary>
    public string Rule { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether it never goes down.</summary>
    public bool OnlyUp { get; set; } = true;
}

/// <summary>A counter the code keeps (« Soupçons »): an analyst measures each page against its rule, the code counts.</summary>
/// <param name="Name">What it counts: « Soupçons ».</param>
/// <param name="Start">Its value when a run starts.</param>
/// <param name="Rule">When it changes, and what happens at some value (« +1 each time Delorme lies; at 3, Claire confronts him »).</param>
/// <param name="OnlyUp">It never goes down.</param>
public sealed record StoryCounter(string Name, int Start = 0, string? Rule = null, bool OnlyUp = true);
