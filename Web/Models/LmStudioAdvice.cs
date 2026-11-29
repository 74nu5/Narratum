namespace Narratum.Web.Models;

/// <summary>
/// Something to fix in LM Studio before generating (decision D6: the author loads the models,
/// Narratum checks), with the command to copy when there is one.
/// </summary>
/// <param name="Message">What is wrong and why it matters, in French.</param>
/// <param name="Command">The <c>lms</c> command that fixes it, or null when it is a setting.</param>
public sealed record LmStudioAdvice(string Message, string? Command = null);
