using System.Collections.Concurrent;

namespace Narratum.Web.Services;

/// <summary>
/// Estimates how many tokens a prompt weighs before it is sent (design 3.C). It starts from about
/// 3.5 characters per token — French on a Mistral-family tokenizer — and calibrates itself, model by
/// model, on the real prompt sizes the server reports after each call. Shared across circuits.
/// </summary>
public sealed class TokenEstimator
{
    /// <summary>Characters per token before any calibration.</summary>
    public const double DefaultCharsPerToken = 3.5;

    // A new observation counts for this much; older ones fade out.
    private const double Smoothing = 0.3;

    private readonly ConcurrentDictionary<string, double> _ratios = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Characters per token for a model: calibrated, or the default.</summary>
    public double CharsPerToken(string? model)
        => model is not null && this._ratios.TryGetValue(model, out var ratio) ? ratio : DefaultCharsPerToken;

    /// <summary>The estimated weight of a text, in tokens.</summary>
    public int Estimate(string? model, string? text)
        => string.IsNullOrEmpty(text) ? 0 : (int)Math.Ceiling(text.Length / this.CharsPerToken(model));

    /// <summary>
    /// Learns from a real call: the prompt had <paramref name="chars"/> characters and the server
    /// counted <paramref name="tokens"/> tokens (chat template included, which errs on the safe side).
    /// </summary>
    public void Observe(string model, int chars, int tokens)
    {
        if (string.IsNullOrWhiteSpace(model) || chars <= 0 || tokens <= 0)
            return;

        var observed = Math.Clamp(chars / (double)tokens, 1.5, 8.0);
        this._ratios.AddOrUpdate(model, observed, (_, old) => (old * (1 - Smoothing)) + (observed * Smoothing));
    }
}
