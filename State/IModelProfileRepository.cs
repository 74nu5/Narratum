namespace Narratum.Core;

/// <summary>
/// Persistence for model profiles: the sampling settings attached to a model (decision D2), set
/// once and applied wherever that model is used.
/// </summary>
public interface IModelProfileRepository
{
    /// <summary>The profile of a model, or null when none was saved.</summary>
    Task<ModelProfile?> GetAsync(string modelId, CancellationToken ct = default);

    /// <summary>Creates or replaces the profile of a model.</summary>
    Task SaveAsync(ModelProfile profile, CancellationToken ct = default);

    /// <summary>Forgets a model's profile; its requests fall back to the defaults.</summary>
    Task DeleteAsync(string modelId, CancellationToken ct = default);
}

/// <summary>
/// Sampling settings of a model. Every field is optional: an empty one means « keep the default »
/// (the agent's own temperature, or the server's value).
/// </summary>
public sealed record ModelProfile(
    string ModelId,
    double? Temperature = null,
    double? TopP = null,
    int? TopK = null,
    double? RepeatPenalty = null,
    double? PresencePenalty = null,
    double? FrequencyPenalty = null,
    int? MaxTokens = null,
    long? Seed = null,
    DateTime UpdatedAt = default,
    double? MinP = null);
