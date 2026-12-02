using System.Runtime.CompilerServices;
using Narratum.Core;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;

namespace Narratum.Web.Tests.Bench;

/// <summary>
/// Replays a frozen run: every agent gets the answer it gave on that page, so the real pipeline
/// (GenerationService, memory, register, scene) runs as it did — without a model. Every request is
/// recorded as the server would receive it: structured answers come back natively, as with LM
/// Studio's json_schema, so no schema is appended to the prompt. No token usage is reported, so the
/// token estimator keeps its default ratio and the context budget stays deterministic.
/// </summary>
public sealed class ScriptedLlmClient : ILlmClient, IStreamingLlmClient
{
    private const int ChunkSize = 40;

    private readonly BenchScenario _scenario;
    private readonly object _lock = new();
    private BenchPage? _page;

    public ScriptedLlmClient(BenchScenario scenario) => this._scenario = scenario;

    /// <summary>Every request, in order, with the page it belongs to.</summary>
    public List<RecordedCall> Calls { get; } = [];

    public string ClientName => "Bench";

    /// <summary>The page the next requests belong to.</summary>
    public void Begin(BenchPage page) => this._page = page;

    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<Result<LlmResponse>> GenerateAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        this.Record(request, null);
        var prompt = request.UserPrompt;
        var text =
            prompt.Contains("=== CONSIGNE : RÉSUMÉ DE CHAPITRE ===", StringComparison.Ordinal) ? this._scenario.ChapterSummary
            : prompt.Contains("=== CONSIGNE : RÉSUMÉ GLOBAL ===", StringComparison.Ordinal) ? this._scenario.GlobalSummary
            : prompt.Contains("\nPAGE 0 :", StringComparison.Ordinal) || prompt.StartsWith("PAGE 0 :", StringComparison.Ordinal) ? this._scenario.Page0Summary
            : prompt.Contains("=== CONSIGNE : RÉSUMÉ DE PAGE ===", StringComparison.Ordinal) ? this.Page.Summary
            : null;
        return Task.FromResult(text is null
            ? Result<LlmResponse>.Fail("Bench: no scripted answer for this request.")
            : Result<LlmResponse>.Ok(new LlmResponse(request.RequestId, text)));
    }

    public Task<Result<T>> GenerateStructuredAsync<T>(LlmRequest request, CancellationToken cancellationToken = default)
    {
        this.Record(request, typeof(T).Name);
        object? answer = typeof(T).Name switch
        {
            nameof(ConsistencyReport) => new ConsistencyReport([]),
            nameof(SheetCompletion) => new SheetCompletion([]),
            nameof(SecretSet) => new SecretSet([]),
            nameof(ProposedChoices) => new ProposedChoices([.. this.Page.Choices.Select(c => new StoryChoice(c.Text, c.Description))]),
            // The frozen run's scene, its changes proved by the page's first sentence: the replay
            // keeps the run's clock and places (the bound on unproven changes is tested apart).
            nameof(SceneUpdate) => this.Page.Scene is { } s
                ? new SceneUpdate(s.ElapsedMinutes, "minute", s.Place, s.Present, TimeProof: this.FirstSentence, PlaceProof: this.FirstSentence)
                : null,
            nameof(CounterReport) => this.Page.Scene is not null ? new CounterReport(this.CounterChanges()) : null,
            nameof(CharacterReport) => this.Page.Scene is { } c
                ? new CharacterReport([], [.. c.Newcomers.Select(n => new Newcomer(n.Name, n.Role, n.Summary, n.Proof, [], []))])
                : null,
            _ => null,
        };
        return Task.FromResult(answer is T typed
            ? Result<T>.Ok(typed)
            : Result<T>.Fail($"Bench: scripted failure for {typeof(T).Name}."));
    }

    public async IAsyncEnumerable<string> GenerateStreamingAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        this.Record(request, null);
        var page = this.Page;
        var stream = page.Notes.Count == 0
            ? page.Text
            : page.Text + "\n\n=== NOTES CACHÉES ===\n" + string.Join("\n", page.Notes.Select(n => "- " + n));
        for (var i = 0; i < stream.Length; i += ChunkSize)
        {
            await Task.Yield();
            yield return stream.Substring(i, Math.Min(ChunkSize, stream.Length - i));
        }
    }

    private BenchPage Page => this._page ?? throw new InvalidOperationException("Bench: Begin(page) was not called.");

    // A passage of the page long enough to prove something (« « Quoi ? » » is too short).
    private string FirstSentence => this.Page.Text.Split(['.', '!', '?', '\n']).Select(s => s.Trim()).FirstOrDefault(s => s.Length >= 20) ?? this.Page.Text;

    // The frozen run's counter, as its narrator wrote it on the page's last line (« Soupçons : 2 »):
    // the change since the previous page, as one passage judged — the page's first sentence (the line
    // itself is taken off the page once the code keeps the counter).
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);

    private IReadOnlyList<CounterReading>? CounterChanges()
    {
        if (this._scenario.Rules.Counter is not { } name)
            return null;

        var written = System.Text.RegularExpressions.Regex.Matches(this.Page.Text, System.Text.RegularExpressions.Regex.Escape(name) + @"\s*:\s*(\d+)");
        if (written.Count == 0)
            return [new CounterReading(name, [])];

        var value = int.Parse(written[^1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var before = this._counters.GetValueOrDefault(name);
        this._counters[name] = value;
        return [new CounterReading(name, value == before ? [] : [new CounterMoment(this.FirstSentence, "Paul Delorme", "selon le run figé", value - before, Question: this.FirstSentence)])];
    }

    private void Record(LlmRequest request, string? structuredType)
    {
        lock (this._lock)
            this.Calls.Add(new RecordedCall(this.Page.Index, this.Calls.Count(c => c.Page == this.Page.Index) + 1, request, structuredType));
    }
}

/// <summary>One request the pipeline sent.</summary>
public sealed record RecordedCall(int Page, int Order, LlmRequest Request, string? StructuredType)
{
    /// <summary>The agent, as the request's metadata names it.</summary>
    public string Agent => this.Request.Metadata.TryGetValue("llm.agentType", out var a) ? a?.ToString() ?? "?" : "?";

    /// <summary>The model the request was routed to.</summary>
    public string Model => this.Request.Metadata.TryGetValue("llm.model", out var m) ? m?.ToString() ?? "?" : "?";
}
