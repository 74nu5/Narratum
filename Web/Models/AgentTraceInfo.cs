namespace Narratum.Web.Models;

/// <summary>
/// One agent's contribution to a generated page, surfaced only in Expert mode.
/// The user normally sees just the final narrative; experts can inspect what each
/// specialized agent (Summary, Narrator, Consistency, Character) produced.
/// </summary>
/// <param name="Agent">The agent's display name.</param>
/// <param name="Role">What it does, in a few words.</param>
/// <param name="Output">What it produced.</param>
/// <param name="DurationMs">How long the call took.</param>
/// <param name="Model">The model that answered; null for traces stored before step 2.</param>
/// <param name="PromptTokens">Tokens the model read, when the server reported them.</param>
/// <param name="CompletionTokens">Tokens it wrote (every attempt), when the server reported them.</param>
/// <param name="FirstTokenMs">For a streamed agent, the wait before its first fragment.</param>
public record AgentTraceInfo(
    string Agent,
    string Role,
    string Output,
    double DurationMs,
    string? Model = null,
    int? PromptTokens = null,
    int? CompletionTokens = null,
    double? FirstTokenMs = null)
{
    /// <summary>
    /// Writing speed: tokens written per second of generation. For a streamed agent the wait
    /// before the first fragment (reading the prompt) is left out; otherwise it is included.
    /// Null without a token count.
    /// </summary>
    public double? TokensPerSecond()
    {
        if (this.CompletionTokens is not > 0)
            return null;

        var seconds = (this.DurationMs - (this.FirstTokenMs ?? 0)) / 1000;
        return seconds > 0 ? this.CompletionTokens / seconds : null;
    }
}
