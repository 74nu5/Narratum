using System.Globalization;
using Narratum.Core;
using Narratum.Llm.LmStudio;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Stages;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// Turns a model's profile (decision D2) and the author's page settings into the parameters of a
/// request, and remembers the last writer model used (decision D4).
/// <para>
/// Layers, from the most general to the most specific: the agent's own temperature and the
/// defaults → the model's profile → the Expert panel's values for this page (narrator only).
/// An empty profile field keeps the layer below.
/// </para>
/// <para>
/// The profile's temperature is the writer's: it applies to the narrator only. Each analysis
/// agent keeps its own (0.1 for consistency, 0.3 for the summary…), even when the writer's model
/// also analyses — a story told at 0.8 must not have its facts checked at 0.8.
/// </para>
/// </summary>
public sealed class ModelProfileService
{
    /// <summary>
    /// Applied to LM Studio models without a profile value: a mild penalty is the first defence
    /// against the loops small models fall into. 1.05 is the value validated on Cydonia 24B in
    /// LM Studio (29/11/2026). Other providers don't accept the field.
    /// </summary>
    public const double DefaultLmStudioRepeatPenalty = 1.05;

    private const string LastWriterModelKey = "writer.lastModel";
    private const string LastAnalystModelKey = "analyst.lastModel";
    private const string SubscriptionKey = "cloud.subscription";

    private readonly IModelProfileRepository _profiles;
    private readonly IAppSettingsRepository _settings;

    public ModelProfileService(IModelProfileRepository profiles, IAppSettingsRepository settings)
    {
        this._profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        this._settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>The saved profile of a model, or null.</summary>
    public Task<ModelProfile?> GetProfileAsync(string modelId, CancellationToken ct = default)
        => this._profiles.GetAsync(modelId, ct);

    /// <summary>Saves a model's profile.</summary>
    public Task SaveProfileAsync(ModelProfile profile, CancellationToken ct = default)
        => this._profiles.SaveAsync(profile, ct);

    /// <summary>Forgets a model's profile.</summary>
    public Task ResetProfileAsync(string modelId, CancellationToken ct = default)
        => this._profiles.DeleteAsync(modelId, ct);

    /// <summary>The writer model used last, or null.</summary>
    public Task<string?> GetLastWriterModelAsync(CancellationToken ct = default)
        => this._settings.GetAsync(LastWriterModelKey, ct);

    /// <summary>Remembers the writer model just used.</summary>
    public Task SetLastWriterModelAsync(string modelId, CancellationToken ct = default)
        => string.IsNullOrWhiteSpace(modelId) ? Task.CompletedTask : this._settings.SetAsync(LastWriterModelKey, modelId, ct);

    /// <summary>
    /// The analyst model used last (decision D7), or null when the writer analyses too — the
    /// default, and what an empty choice in the Expert panel means.
    /// </summary>
    public async Task<string?> GetLastAnalystModelAsync(CancellationToken ct = default)
    {
        var value = await this._settings.GetAsync(LastAnalystModelKey, ct);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Remembers the analyst just used; null or empty means « the writer analyses too ».</summary>
    public Task SetLastAnalystModelAsync(string? modelId, CancellationToken ct = default)
        => this._settings.SetAsync(LastAnalystModelKey, modelId?.Trim() ?? string.Empty, ct);

    /// <summary>The Azure subscription chosen last, or « local » (<see cref="AzureFoundryState.LocalOnly"/>); null if never chosen.</summary>
    public async Task<string?> GetSubscriptionChoiceAsync(CancellationToken ct = default)
    {
        var value = await this._settings.GetAsync(SubscriptionKey, ct);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Remembers the subscription choice, « local » included.</summary>
    public Task SetSubscriptionChoiceAsync(string subscriptionId, CancellationToken ct = default)
        => string.IsNullOrWhiteSpace(subscriptionId) ? Task.CompletedTask : this._settings.SetAsync(SubscriptionKey, subscriptionId, ct);

    /// <summary>Builds the parameters for one agent's request to a model.</summary>
    public async Task<LlmParameters> BuildAsync(
        string modelId,
        AgentType agent,
        double agentTemperature,
        SamplingOverride? pageOverride,
        CancellationToken ct = default)
    {
        var profile = await this._profiles.GetAsync(modelId, ct);
        var page = agent == AgentType.Narrator ? pageOverride : null;
        var defaults = LlmParameters.Default;

        return defaults with
        {
            Temperature = page?.Temperature
                ?? (agent == AgentType.Narrator ? profile?.Temperature : null)
                ?? agentTemperature,
            TopP = page?.TopP ?? profile?.TopP ?? defaults.TopP,
            MaxTokens = page?.MaxTokens ?? profile?.MaxTokens ?? defaults.MaxTokens,
            TopK = page?.TopK ?? profile?.TopK,
            MinP = page?.MinP ?? profile?.MinP,
            RepeatPenalty = page?.RepeatPenalty ?? profile?.RepeatPenalty
                ?? (LmStudioModelRef.IsLmStudioModel(modelId) ? DefaultLmStudioRepeatPenalty : null),
            PresencePenalty = page?.PresencePenalty ?? profile?.PresencePenalty,
            FrequencyPenalty = page?.FrequencyPenalty ?? profile?.FrequencyPenalty,
            Seed = page?.Seed ?? profile?.Seed,
        };
    }

    /// <summary>One line, in French, of what was actually sent — for the Expert backstage.</summary>
    public static string Describe(LlmParameters p)
    {
        var parts = new List<string>
        {
            $"température {Format(p.Temperature)}",
            $"top-p {Format(p.TopP)}",
            $"tokens max {p.MaxTokens}",
        };

        if (p.TopK is { } topK)
            parts.Add($"top-k {topK}");
        if (p.MinP is { } minP)
            parts.Add($"min-p {Format(minP)}");
        if (p.RepeatPenalty is { } repeat)
            parts.Add($"pénalité de répétition {Format(repeat)}");
        if (p.PresencePenalty is { } presence)
            parts.Add($"présence {Format(presence)}");
        if (p.FrequencyPenalty is { } frequency)
            parts.Add($"fréquence {Format(frequency)}");
        if (p.Seed is { } seed)
            parts.Add($"graine {seed}");

        return string.Join(" · ", parts);
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR"));
}
