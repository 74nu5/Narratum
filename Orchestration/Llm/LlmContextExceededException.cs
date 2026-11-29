namespace Narratum.Orchestration.Llm;

/// <summary>
/// The model's context is full. On a local server the context of a loaded model is one pool
/// shared by every client — LM Studio's own chat included — so this usually means another
/// conversation is using the same model, not that Narratum's prompt alone was too long.
/// The message is meant for the author, in French.
/// </summary>
public sealed class LlmContextExceededException : InvalidOperationException
{
    private const string AuthorMessage =
        "Le contexte du modèle est saturé. Une autre conversation utilise peut-être le même modèle "
        + "dans LM Studio : termine-la ou attends, puis relance la génération.";

    public LlmContextExceededException()
        : base(AuthorMessage)
    {
    }

    public LlmContextExceededException(Exception innerException)
        : base(AuthorMessage, innerException)
    {
    }

    /// <summary>
    /// True when a provider error says the context is full. LM Studio answers « Context size has
    /// been exceeded »; OpenAI-compatible servers use <c>context_length_exceeded</c>.
    /// </summary>
    public static bool Matches(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("Context size has been exceeded", StringComparison.OrdinalIgnoreCase)
                || message.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
                || message.Contains("maximum context length", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
