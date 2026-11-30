using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Prompty.Core;

namespace Narratum.Web.Services.Prompting;

/// <summary>
/// Loads and renders the <c>.prompty</c> files of the <c>Prompts</c> folder (design
/// « conception-prompts », couche 3) into the messages Narratum sends through its own
/// <see cref="IChatClient"/>. Only Prompty's render and parse steps run: no provider is registered
/// and no model is called — execution, streaming, structured output and token counts stay
/// Narratum's. <see cref="PromptTemplates"/> is the entry point the code uses.
/// </summary>
public sealed partial class PromptyPromptRenderer
{
    /// <summary>The folder, next to the application, that holds the <c>.prompty</c> files.</summary>
    public const string PromptsFolder = "Prompts";

    // PromptyBuilder registers the jinja2 and mustache renderers and the prompty parser in a static
    // registry: once per process is enough.
    private static readonly Lazy<PromptyBuilder> Registration = new(() => new PromptyBuilder());

    private readonly string _folder;
    private readonly ConcurrentDictionary<string, Agent> _loaded = new(StringComparer.Ordinal);

    /// <param name="folder">The folder of the <c>.prompty</c> files; by default <see cref="PromptsFolder"/> next to the application.</param>
    public PromptyPromptRenderer(string? folder = null)
    {
        this._folder = folder ?? Path.Combine(AppContext.BaseDirectory, PromptsFolder);
        _ = Registration.Value;
    }

    /// <summary>The prompt definition (frontmatter and template), loaded once per name.</summary>
    public Agent Load(string name)
        => this._loaded.GetOrAdd(name, n =>
        {
            var path = Path.Combine(this._folder, n + ".prompty");
            // Prompty keeps the template's line endings: a CRLF file would put a « \r » in every line
            // sent to the model (seen in the spike). .gitattributes pins the files to LF.
            if (File.Exists(path) && File.ReadAllText(path).Contains('\r'))
                throw new InvalidOperationException($"« {n}.prompty » a des fins de ligne CRLF : il doit être en LF (voir .gitattributes).");
            return PromptyLoader.Load(path);
        });

    /// <summary>The model options the file declares (temperature, tokens max…), or null.</summary>
    public ModelOptions? Options(string name) => this.Load(name).Model?.Options;

    /// <summary>Renders the prompt with its inputs and returns the messages to send.</summary>
    public async Task<IReadOnlyList<ChatMessage>> RenderAsync(string name, IReadOnlyDictionary<string, object?> inputs)
    {
        var agent = this.Load(name);
        var safe = inputs.ToDictionary(i => i.Key, i => i.Value is string text ? Neutralise(text) : i.Value);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var messages = await Pipeline.PrepareAsync(agent, safe);
                return [.. messages.Select(ToChatMessage)];
            }
            catch (InvalidOperationException ex) when (attempt < MaxNonceAttempts && ex.Message.Contains("nonce mismatch", StringComparison.Ordinal))
            {
                // Prompty.Core 2.1.0 marks each role line with a random 16-hex-digit nonce, then reads
                // the attribute back as a number when it looks like one (« 4512e98765432101 », all
                // digits): about one render in 700 then fails its own check. A new render draws a new nonce.
            }
        }
    }

    /// <summary>How many renders a prompt gets before Prompty's nonce misreading is let through.</summary>
    private const int MaxNonceAttempts = 5;

    /// <summary>
    /// Prompty reads role markers in the rendered text: a line of the story that is exactly
    /// « user: » (or system:, assistant:…) would split the message (seen in the spike's tests). The
    /// French spacing « user : » keeps the line as it reads and is no marker any more.
    /// </summary>
    public static string Neutralise(string text)
        => RoleMarkerLine().Replace(text, m => m.Groups["role"].Value + m.Groups["attrs"].Value + " :" + m.Groups["rest"].Value);

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<role>system|user|assistant|developer|tool)(?<attrs>\[[^\]\n]*\])?:(?<rest>[ \t\r]*)$",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex RoleMarkerLine();

    private static ChatMessage ToChatMessage(Message message)
    {
        var role = message.Role switch
        {
            Role.System or Role.Developer => ChatRole.System,
            Role.Assistant => ChatRole.Assistant,
            Role.Tool => ChatRole.Tool,
            _ => ChatRole.User,
        };

        // Narratum sends text only; a non-text part would be a template error worth seeing.
        var text = string.Concat(message.Parts.Select(p => p is TextPart t
            ? t.Value
            : throw new InvalidOperationException($"Unexpected {p.GetType().Name} in a rendered prompt.")));
        return new ChatMessage(role, text);
    }
}
