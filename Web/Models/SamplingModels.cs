namespace Narratum.Web.Models;

/// <summary>
/// Sampling values the author set for the page about to be written (Expert panel). They apply to
/// the narrator only; an empty field keeps the model's profile, then the default.
/// </summary>
public sealed record SamplingOverride(
    double? Temperature = null,
    double? TopP = null,
    int? TopK = null,
    double? RepeatPenalty = null,
    double? PresencePenalty = null,
    double? FrequencyPenalty = null,
    int? MaxTokens = null,
    long? Seed = null,
    double? MinP = null);

/// <summary>Something the author should know about the page that was just written.</summary>
public enum GenerationNoticeKind
{
    /// <summary>The narrator looped: the stream was cut and the text trimmed to its last sane sentence.</summary>
    LoopCut,

    /// <summary>The narrator ran into its token limit: the text was trimmed to its last full sentence.</summary>
    LengthCut,
}

/// <summary>A notice raised while a page is generated, with the text actually kept when it changed.</summary>
public sealed record GenerationNotice(GenerationNoticeKind Kind, string Message, string? KeptText = null);
