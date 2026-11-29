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
public record AgentTraceInfo(
    string Agent,
    string Role,
    string Output,
    double DurationMs,
    string? Model = null);
