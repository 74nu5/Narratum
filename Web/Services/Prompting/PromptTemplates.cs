using Microsoft.Extensions.AI;
using Prompty.Core;

namespace Narratum.Web.Services.Prompting;

/// <summary>
/// Narratum's prompt texts (design « conception-prompts », étape 1): every wording sent to a model
/// lives in a <c>Prompts/**.prompty</c> file; the C# only prepares the data. A file is either a
/// fragment (<see cref="Text"/>: its body, rendered as is — no role parsing) or a whole prompt
/// (<see cref="Messages"/>: system and user messages). Rendering is synchronous in Prompty.Core
/// 2.1: the task is checked, so a future asynchronous renderer fails loudly instead of blocking.
/// </summary>
public static class PromptTemplates
{
    private static readonly PromptyPromptRenderer Renderer = new();

    /// <summary>A fragment's text: the rendered body, without the file's final line break.</summary>
    public static string Text(string name, Dictionary<string, object?>? inputs = null)
    {
        var agent = Renderer.Load(name);
        var text = Completed(Pipeline.RenderAsync(agent, Pipeline.ValidateInputs(agent, inputs ?? [])), name);
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    /// <summary>A whole prompt's messages (system, user…), role markers of the data neutralised.</summary>
    public static IReadOnlyList<ChatMessage> Messages(string name, Dictionary<string, object?> inputs)
        => Completed(Renderer.RenderAsync(name, inputs), name);

    /// <summary>
    /// An analyst's own settings, from its file's header (<c>model: options:</c>): its temperature
    /// and its token cap, each null when the file declares none.
    /// </summary>
    public static AnalystSettings Settings(string name)
    {
        var options = Renderer.Options(name);
        return new AnalystSettings(
            options?.Temperature is { } temperature ? Math.Round(Convert.ToDouble(temperature, System.Globalization.CultureInfo.InvariantCulture), 2) : null,
            options?.MaxOutputTokens is { } cap ? Convert.ToInt32(cap, System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    /// <summary>The text, or empty when it is null or only white space: a template tests it with « if ».</summary>
    public static string Blank(string? text) => string.IsNullOrWhiteSpace(text) ? string.Empty : text;

    /// <summary>The trimmed text, or empty when it is null or only white space.</summary>
    public static string Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();

    /// <summary>A list as a template input.</summary>
    public static List<object?> List<T>(IEnumerable<T>? items, Func<T, object?> map) => [.. (items ?? []).Select(map)];

    private static T Completed<T>(Task<T> task, string name)
        => task.IsCompleted
            ? task.GetAwaiter().GetResult()
            : throw new InvalidOperationException($"Le rendu du gabarit « {name} » n'est plus synchrone : PromptTemplates doit devenir asynchrone.");
}

/// <summary>An analyst's temperature and token cap, as its file declares them.</summary>
public sealed record AnalystSettings(double? Temperature, int? MaxTokens);
