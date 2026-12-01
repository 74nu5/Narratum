using System.Globalization;

namespace Narratum.Web.Models;

/// <summary>The narrator's prompt for the next page, before it is written (P6: shown in Expert mode).</summary>
/// <param name="System">The system message.</param>
/// <param name="User">The message, memory included.</param>
/// <param name="Context">The context gauge: tokens, full pages, summaries.</param>
/// <param name="Parameters">The sampling parameters that would be sent.</param>
/// <param name="Plan">The page's plan.</param>
/// <param name="Warnings">What the plan warns about.</param>
public sealed record NarratorPromptPreview(
    string System,
    string User,
    string Context,
    string Parameters,
    string Plan,
    IReadOnlyList<string> Warnings);

/// <summary>A step of a page's generation starting (no result yet) or ending (with its trace).</summary>
/// <param name="Step">The step's key (see <see cref="GenerationTimeline"/>).</param>
/// <param name="Result">The step's trace once it ends; null when it starts.</param>
public sealed record GenerationProgress(string Step, AgentTraceInfo? Result = null)
{
    /// <summary>True when the step has ended.</summary>
    public bool IsDone => this.Result is not null;
}

/// <summary>Where a step stands.</summary>
public enum TimelineStepState
{
    Pending,
    Running,
    Done,
}

/// <summary>One step of the Expert timeline: what it is, where it stands, what it cost.</summary>
public sealed class TimelineStep
{
    public required string Key { get; init; }

    public required string Name { get; init; }

    public TimelineStepState State { get; set; }

    public double DurationMs { get; set; }

    public int? PromptTokens { get; set; }

    public int? CompletionTokens { get; set; }

    public double? FirstTokenMs { get; set; }

    /// <summary>A short note: the context gauge for the narrator, the chapter for a closure.</summary>
    public string? Note { get; set; }

    /// <summary>Tokens written per second (the wait before the first token left out when known).</summary>
    public double? TokensPerSecond
    {
        get
        {
            if (this.CompletionTokens is not > 0)
                return null;
            var seconds = (this.DurationMs - (this.FirstTokenMs ?? 0)) / 1000;
            return seconds > 0 ? this.CompletionTokens / seconds : null;
        }
    }

    /// <summary>« 12,4 s · 520 tokens · 41 tokens/s · prompt 2 180 ».</summary>
    public string Details()
    {
        var french = CultureInfo.GetCultureInfo("fr-FR");
        var parts = new List<string>();
        if (this.DurationMs > 0)
        {
            var seconds = this.DurationMs / 1000;
            parts.Add(seconds < 60
                ? seconds.ToString("0.0", french) + " s"
                : $"{(int)(seconds / 60)} min {(int)(seconds % 60):00} s");
        }

        if (this.FirstTokenMs is { } first)
            parts.Add("1er mot à " + (first / 1000).ToString("0.0", french) + " s");
        if (this.CompletionTokens is { } tokens)
            parts.Add($"{tokens.ToString("N0", french)} tokens");
        if (this.TokensPerSecond is { } speed)
            parts.Add(speed.ToString(speed < 10 ? "0.0" : "0", french) + " tokens/s");
        if (this.PromptTokens is { } prompt)
            parts.Add($"prompt {prompt.ToString("N0", french)}");
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// The steps of a page's generation, for the progress label and the Expert timeline: built live
/// from the service's progress, or afterwards from the page's stored traces.
/// </summary>
public static class GenerationTimeline
{
    public const string Memory = "memoire";
    public const string Narrator = "narrateur";
    public const string Save = "enregistrement";
    public const string PageSummary = "resume";
    public const string Consistency = "coherence";
    public const string Characters = "personnages";
    public const string Choices = "choix";
    public const string Secrets = "secrets";
    public const string Image = "image";
    public const string Chapter = "chapitre";
    public const string Sheets = "fiches";

    /// <summary>The trace of the sheets agent.</summary>
    public const string SheetsAgent = "Fiches";

    /// <summary>The trace that records a page's hidden directive: not a step of its own.</summary>
    public const string DirectiveAgent = "Consigne cachée";

    private static readonly (string Key, string Name, string Running)[] Known =
    [
        (Memory, "Mémoire", "Préparation de la mémoire de l'histoire…"),
        (Narrator, "Narrateur", "Le narrateur écrit…"),
        (Save, "Enregistrement", "Enregistrement de la page…"),
        (Consistency, "Cohérence", "Vérification et correction de la cohérence…"),
        (PageSummary, "Résumé de page", "Résumé de la page…"),
        (Characters, "Scène et personnages", "Mise à jour de la scène et des personnages…"),
        (Sheets, "Fiches complétées", "Complétion des fiches de personnages…"),
        (Choices, "Choix", "Préparation des choix…"),
        (Secrets, "Secrets", "Repérage des secrets…"),
        (Image, "Illustration", "Création de l'illustration…"),
        (Chapter, "Clôture du chapitre", "Clôture du chapitre et mise à jour du résumé global…"),
    ];

    /// <summary>What to show while a step runs: « Le narrateur écrit… ».</summary>
    public static string RunningLabel(string key)
        => Known.FirstOrDefault(k => k.Key == key).Running ?? "Génération en cours…";

    /// <summary>The steps every page goes through, all pending; the illustration when asked for.</summary>
    public static List<TimelineStep> Planned(bool withImage)
        =>
        [
            .. Known
                .Where(k => k.Key != Chapter && k.Key != Sheets && (withImage || k.Key != Image))
                .Select(k => new TimelineStep { Key = k.Key, Name = k.Name }),
        ];

    /// <summary>Applies a progress event: a step starts, or ends with its measures.</summary>
    public static void Apply(List<TimelineStep> steps, GenerationProgress progress)
    {
        var step = steps.FirstOrDefault(s => s.Key == progress.Step);
        if (step is null)
        {
            var known = Known.FirstOrDefault(k => k.Key == progress.Step);
            step = new TimelineStep { Key = progress.Step, Name = known.Name ?? progress.Step };

            // The sheets step comes right after the scene and the characters, not after the choices.
            var after = progress.Step == Sheets ? steps.FindIndex(s => s.Key == Characters) : -1;
            if (after >= 0)
                steps.Insert(after + 1, step);
            else
                steps.Add(step);
        }

        if (progress.Result is not { } result)
        {
            step.State = TimelineStepState.Running;
            return;
        }

        step.State = TimelineStepState.Done;
        Fill(step, result);
    }

    /// <summary>
    /// The timeline of a page already written, from its traces: what ran before the narrator makes
    /// up the memory step, the chapter summaries after the page make up the closure.
    /// </summary>
    public static List<TimelineStep> FromTraces(IReadOnlyList<AgentTraceInfo> traces)
    {
        var steps = new List<TimelineStep>();
        var narratorSeen = false;
        TimelineStep? memory = null;
        TimelineStep? chapter = null;
        string? gauge = null;

        foreach (var trace in traces)
        {
            switch (trace.Agent)
            {
                case "Narrateur":
                    narratorSeen = true;
                    var narrator = Done(Narrator, trace);
                    narrator.Note = gauge;
                    steps.Add(narrator);
                    break;
                case "Contexte":
                    // The narrator's context gauge, recorded just before it.
                    gauge = trace.Output.Split(" · ")[0];
                    break;
                case "Paramètres" or "Anti-boucle" or DirectiveAgent:
                    break;
                case "Enregistrement":
                    steps.Add(Done(Save, trace));
                    break;
                case "Résumé de page":
                    steps.Add(Done(PageSummary, trace));
                    break;
                case "Cohérence":
                    steps.Add(Done(Consistency, trace));
                    break;
                case "Personnages":
                    steps.Add(Done(Characters, trace));
                    break;
                case SheetsAgent:
                    steps.Add(Done(Sheets, trace));
                    break;
                case "Choix":
                    steps.Add(Done(Choices, trace));
                    break;
                case "Secrets":
                    steps.Add(Done(Secrets, trace));
                    break;
                case "Image":
                    steps.Add(Done(Image, trace));
                    break;
                case var _ when !narratorSeen:
                    // The memory's catch-up and the « Mémoire » trace itself.
                    memory ??= Insert(steps, 0, Memory);
                    Add(memory, trace);
                    break;
                default:
                    // A chapter closing after the page: « Chapitre n », « Résumé global ».
                    chapter ??= Insert(steps, steps.Count, Chapter);
                    Add(chapter, trace);
                    if (trace.Agent.StartsWith("Chapitre", StringComparison.Ordinal))
                        chapter.Note = trace.Agent;
                    break;
            }
        }

        return steps;
    }

    private static TimelineStep Done(string key, AgentTraceInfo trace)
    {
        var step = new TimelineStep { Key = key, Name = Known.First(k => k.Key == key).Name, State = TimelineStepState.Done };
        Fill(step, trace);
        return step;
    }

    private static TimelineStep Insert(List<TimelineStep> steps, int index, string key)
    {
        var step = new TimelineStep { Key = key, Name = Known.First(k => k.Key == key).Name, State = TimelineStepState.Done };
        steps.Insert(index, step);
        return step;
    }

    private static void Fill(TimelineStep step, AgentTraceInfo trace)
    {
        step.DurationMs = trace.DurationMs;
        step.PromptTokens = trace.PromptTokens;
        step.CompletionTokens = trace.CompletionTokens;
        step.FirstTokenMs = trace.FirstTokenMs;
    }

    private static void Add(TimelineStep step, AgentTraceInfo trace)
    {
        step.DurationMs += trace.DurationMs;
        if (trace.PromptTokens is { } prompt)
            step.PromptTokens = (step.PromptTokens ?? 0) + prompt;
        if (trace.CompletionTokens is { } completion)
            step.CompletionTokens = (step.CompletionTokens ?? 0) + completion;
    }
}
