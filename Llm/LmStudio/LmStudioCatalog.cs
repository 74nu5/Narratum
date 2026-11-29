using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Narratum.Llm.Configuration;

namespace Narratum.Llm.LmStudio;

/// <summary>A model LM Studio knows about, as its catalogue describes it.</summary>
/// <param name="Key">The id to send in requests.</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="Type">"llm", "embedding"… (null when the server doesn't say).</param>
/// <param name="ParamsString">Size, e.g. "24B".</param>
/// <param name="Quantization">e.g. "Q4_K_M".</param>
/// <param name="SizeBytes">File size on disk.</param>
/// <param name="MaxContextLength">The longest context the model supports.</param>
/// <param name="IsLoaded">True when loaded, false when not, null when the server doesn't say.</param>
/// <param name="LoadedContextLength">The context it was actually loaded with, when loaded.</param>
/// <param name="ReasoningDefault">The model's default reasoning setting ("on", "off", "low"…), null when it has none.</param>
/// <param name="ReasoningOptions">The reasoning settings the model allows, empty when it has none.</param>
/// <param name="LoadedIdentifier">
/// The id requests must use to reach the loaded instance: the key, or the alias given with
/// <c>lms load --identifier</c>. Null when not loaded or when the server doesn't say.
/// </param>
public sealed record LmStudioModel(
    string Key,
    string DisplayName,
    string? Type = null,
    string? ParamsString = null,
    string? Quantization = null,
    long? SizeBytes = null,
    int? MaxContextLength = null,
    bool? IsLoaded = null,
    int? LoadedContextLength = null,
    string? ReasoningDefault = null,
    IReadOnlyList<string>? ReasoningOptions = null,
    string? LoadedIdentifier = null)
{
    /// <summary>Text models only: embedding models can't write a story.</summary>
    public bool IsTextModel
        => this.Type is null || !this.Type.Contains("embed", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The model thinks before answering unless told otherwise, and could be told not to: every
    /// call then costs its reasoning tokens for nothing Narratum uses.
    /// </summary>
    public bool ReasonsByDefault
        => this.ReasoningDefault is { } setting
           && !string.Equals(setting, "off", StringComparison.OrdinalIgnoreCase)
           && (this.ReasoningOptions ?? []).Contains("off", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Loaded only under an alias. Narratum sends the model's key, which the alias doesn't
    /// answer to: LM Studio could load a second copy, and two copies don't fit in the VRAM.
    /// </summary>
    public bool IsLoadedUnderAlias
        => this.IsLoaded == true
           && this.LoadedIdentifier is { } id
           && !string.Equals(id, this.Key, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the catalogue read returned: the models, or why the server could not be read.</summary>
public sealed record LmStudioCatalogResult(bool IsReachable, IReadOnlyList<LmStudioModel> Models, string? Error = null)
{
    /// <summary>The server answered nothing.</summary>
    public static LmStudioCatalogResult Unreachable(string error) => new(false, [], error);
}

/// <summary>Reads the models LM Studio serves, with their load state.</summary>
public interface ILmStudioCatalog
{
    /// <summary>Lists the models; never throws for an unreachable server.</summary>
    Task<LmStudioCatalogResult> GetModelsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads LM Studio's native catalogue (<c>/api/v1/models</c>: load state, context, size), falling
/// back to the OpenAI-compatible <c>/v1/models</c> list when the native API is unavailable. The
/// payload is parsed tolerantly: field names follow LM Studio's documentation, but the envelope
/// (<c>models</c>, <c>data</c> or a bare array) is accepted in any of its likely shapes.
/// </summary>
public sealed class LmStudioCatalog : ILmStudioCatalog
{
    private readonly HttpClient _http;
    private readonly LmStudioConfig _config;
    private readonly ILogger _logger;

    public LmStudioCatalog(HttpClient http, LmStudioConfig config, ILogger<LmStudioCatalog>? logger = null)
    {
        this._http = http ?? throw new ArgumentNullException(nameof(http));
        this._config = config ?? throw new ArgumentNullException(nameof(config));
        this._logger = logger ?? NullLogger<LmStudioCatalog>.Instance;
    }

    public async Task<LmStudioCatalogResult> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        if (!this._config.Enabled)
            return LmStudioCatalogResult.Unreachable("LM Studio est désactivé dans la configuration.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, this._config.CatalogTimeoutSeconds)));

        try
        {
            var native = await this.TryReadAsync($"{this._config.ServerRoot}/api/v1/models", timeout.Token);
            if (native is not null)
                return new LmStudioCatalogResult(true, native);

            var openAi = await this.TryReadAsync($"{this._config.BaseUrl.TrimEnd('/')}/models", timeout.Token);
            return openAi is not null
                ? new LmStudioCatalogResult(true, openAi)
                : LmStudioCatalogResult.Unreachable("LM Studio a répondu, mais sans liste de modèles lisible.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            this._logger.LogInformation("LM Studio unreachable at {BaseUrl}: {Message}", this._config.BaseUrl, ex.Message);
            return LmStudioCatalogResult.Unreachable(
                $"LM Studio injoignable sur {this._config.BaseUrl} — lance « lms server start ».");
        }
    }

    /// <summary>Reads one endpoint; null when it is missing or its payload can't be understood.</summary>
    private async Task<IReadOnlyList<LmStudioModel>?> TryReadAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await this._http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return Parse(json);
        }
        catch (JsonException ex)
        {
            this._logger.LogWarning(ex, "Unreadable LM Studio catalogue from {Url}", url);
            return null;
        }
    }

    /// <summary>Parses a catalogue payload. Exposed for tests.</summary>
    public static IReadOnlyList<LmStudioModel>? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var items = Envelope(document.RootElement);
        if (items is null)
            return null;

        var models = new List<LmStudioModel>();
        foreach (var item in items.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var key = String(item, "key") ?? String(item, "id") ?? String(item, "model_key");
            if (string.IsNullOrWhiteSpace(key))
                continue;

            var (isLoaded, loadedContext, loadedIds) = LoadState(item);
            var (reasoningDefault, reasoningOptions) = Reasoning(item);
            models.Add(new LmStudioModel(
                key,
                String(item, "display_name") ?? key,
                String(item, "type"),
                String(item, "params_string"),
                Quantization(item),
                Int64(item, "size_bytes"),
                (int?)Int64(item, "max_context_length"),
                isLoaded,
                loadedContext,
                reasoningDefault,
                reasoningOptions,
                loadedIds.Contains(key, StringComparer.OrdinalIgnoreCase) ? key : loadedIds.FirstOrDefault()));
        }

        return models;
    }

    private static JsonElement? Envelope(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root;

        foreach (var name in new[] { "models", "data" })
        {
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty(name, out var array)
                && array.ValueKind == JsonValueKind.Array)
            {
                return array;
            }
        }

        return null;
    }

    /// <summary>
    /// v1 says « loaded » with a non-empty <c>loaded_instances</c> (whose config carries the real
    /// context length, and whose id is the one requests must use); v0 with <c>state: "loaded"</c>;
    /// the OpenAI list doesn't say at all.
    /// </summary>
    private static (bool? IsLoaded, int? ContextLength, IReadOnlyList<string> InstanceIds) LoadState(JsonElement item)
    {
        if (item.TryGetProperty("loaded_instances", out var instances) && instances.ValueKind == JsonValueKind.Array)
        {
            int? context = null;
            var ids = new List<string>();
            foreach (var instance in instances.EnumerateArray())
            {
                if (instance.ValueKind != JsonValueKind.Object)
                    continue;

                if (String(instance, "id") is { } id)
                    ids.Add(id);

                context ??= instance.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object
                    ? (int?)Int64(config, "context_length")
                    : null;
            }

            return instances.GetArrayLength() > 0 ? (true, context, ids) : (false, null, ids);
        }

        var state = String(item, "state");
        return state is null ? (null, null, []) : (string.Equals(state, "loaded", StringComparison.OrdinalIgnoreCase), null, []);
    }

    /// <summary>
    /// <c>capabilities.reasoning</c> of the v1 catalogue: <c>default</c> and <c>allowed_options</c>.
    /// Absent for models that don't reason.
    /// </summary>
    private static (string? Default, IReadOnlyList<string> Options) Reasoning(JsonElement item)
    {
        if (!item.TryGetProperty("capabilities", out var capabilities)
            || capabilities.ValueKind != JsonValueKind.Object
            || !capabilities.TryGetProperty("reasoning", out var reasoning)
            || reasoning.ValueKind != JsonValueKind.Object)
        {
            return (null, []);
        }

        var options = reasoning.TryGetProperty("allowed_options", out var allowed) && allowed.ValueKind == JsonValueKind.Array
            ? allowed.EnumerateArray()
                .Where(o => o.ValueKind == JsonValueKind.String)
                .Select(o => o.GetString()!)
                .ToList()
            : [];

        return (String(reasoning, "default"), options);
    }

    private static string? Quantization(JsonElement item)
    {
        if (!item.TryGetProperty("quantization", out var quantization))
            return null;

        return quantization.ValueKind switch
        {
            JsonValueKind.String => quantization.GetString(),
            JsonValueKind.Object => String(quantization, "name"),
            _ => null,
        };
    }

    private static string? String(JsonElement item, string name)
        => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Int64(JsonElement item, string name)
        => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;
}
