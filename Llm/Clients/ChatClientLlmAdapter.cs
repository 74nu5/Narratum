using System.ClientModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Narratum.Core;
using Narratum.Llm.Configuration;
using Narratum.Llm.Lifecycle;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Stages;

namespace Narratum.Llm.Clients;

/// <summary>
/// Adaptateur qui connecte un IChatClient (Microsoft.Extensions.AI)
/// à l'interface ILlmClient de Narratum.
/// Supporte le routing par agent via les métadonnées de LlmRequest.
/// </summary>
public sealed class ChatClientLlmAdapter : ILlmClient, IStreamingLlmClient, IModelCatalogProvider, IDisposable
{
    private readonly IChatClient _chatClient;
    private readonly LlmClientConfig _config;
    private readonly ILogger _logger;

    // Ensures a requested model is loaded before use and maps it to the concrete id the
    // provider actually serves. Foundry Local rejects requests for models it hasn't loaded,
    // and its OpenAI endpoint serves by concrete id (e.g. "Phi-4-mini-...-cpu:5"), not alias.
    private readonly ILlmLifecycleManager? _lifecycleManager;

    // Which sampling parameters each model refuses. Shared process-wide (see DI) so one rejection
    // spares every later agent the round trip — a page runs ~7 LLM calls.
    private readonly ModelParameterCapabilities _capabilities;

    private readonly Dictionary<string, string> _servedIdCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private bool _disposed;

    /// <summary>
    /// Clé de métadonnée pour spécifier le modèle dans une LlmRequest.
    /// </summary>
    public const string ModelMetadataKey = "llm.model";

    /// <summary>
    /// Clé de métadonnée pour spécifier le type d'agent dans une LlmRequest.
    /// </summary>
    public const string AgentTypeMetadataKey = "llm.agentType";

    public string ClientName => _config.Provider switch
    {
        LlmProviderType.FoundryLocal => "FoundryLocalClient",
        LlmProviderType.Ollama => "OllamaClient",
        LlmProviderType.LmStudio => "LmStudioClient",
        _ => "ChatClient"
    };

    public ChatClientLlmAdapter(
        IChatClient chatClient,
        LlmClientConfig config,
        ILogger<ChatClientLlmAdapter>? logger = null,
        ILlmLifecycleManager? lifecycleManager = null,
        ModelParameterCapabilities? capabilities = null)
    {
        _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger ?? NullLogger<ChatClientLlmAdapter>.Instance;
        _lifecycleManager = lifecycleManager;
        _capabilities = capabilities ?? new ModelParameterCapabilities();
    }

    /// <summary>
    /// Ensures the requested model is loaded and returns the concrete id the provider
    /// serves it under (which is what the request must send). Cached per adapter so each
    /// model is resolved/loaded at most once. Without a lifecycle manager (e.g. Ollama),
    /// the requested name is returned unchanged.
    /// </summary>
    private async Task<string> ResolveServedModelIdAsync(string requestedModel, CancellationToken cancellationToken)
    {
        if (_lifecycleManager is null || string.IsNullOrWhiteSpace(requestedModel))
            return requestedModel;

        if (_servedIdCache.TryGetValue(requestedModel, out var cached))
            return cached;

        await _loadLock.WaitAsync(cancellationToken);
        try
        {
            if (_servedIdCache.TryGetValue(requestedModel, out cached))
                return cached;

            var servedId = await _lifecycleManager.EnsureModelAvailableAsync(requestedModel, cancellationToken);
            _servedIdCache[requestedModel] = servedId;
            return servedId;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    public async Task<Result<LlmResponse>> GenerateAsync(
        LlmRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var modelName = ResolveModelName(request);
        _logger.LogDebug("Generating with model {Model} via {Provider}", modelName, _config.Provider);

        try
        {
            var servedModelId = await ResolveServedModelIdAsync(modelName, cancellationToken);

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, request.SystemPrompt),
                new(ChatRole.User, request.UserPrompt)
            };

            var stopwatch = Stopwatch.StartNew();
            var chatResponse = await GetResponseWithParamFallbackAsync(messages, servedModelId, request, cancellationToken);
            stopwatch.Stop();

            // Reasoning models may leave their <think> block in the text when the server doesn't
            // split it out: it is never part of the answer.
            var content = ThinkTagFilter.Strip(chatResponse.Text);
            if (string.IsNullOrEmpty(content))
            {
                return Result<LlmResponse>.Fail("LLM returned empty content");
            }

            var promptTokens = (int)(chatResponse.Usage?.InputTokenCount ?? 0);
            var completionTokens = (int)(chatResponse.Usage?.OutputTokenCount ?? 0);
            LlmUsage.Record(request, promptTokens, completionTokens);

            _logger.LogDebug("Generated {Tokens} tokens in {Duration}ms",
                completionTokens, stopwatch.ElapsedMilliseconds);

            var metadata = new Dictionary<string, object>
            {
                ["provider"] = _config.Provider.ToString()
            };

            if (chatResponse.ModelId is not null)
                metadata["model"] = chatResponse.ModelId;
            if (chatResponse.FinishReason == ChatFinishReason.Length)
                metadata[StructuredLlm.CutMetadataKey] = true;

            return Result<LlmResponse>.Ok(new LlmResponse(
                requestId: request.RequestId,
                content: content,
                promptTokens: promptTokens,
                completionTokens: completionTokens,
                generationDuration: stopwatch.Elapsed,
                metadata: metadata));
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result<LlmResponse>.Fail("Request cancelled");
        }
        catch (TaskCanceledException)
        {
            _logger.LogWarning("LLM request timed out after {Timeout}s", _config.TimeoutSeconds);
            return Result<LlmResponse>.Fail(
                $"LLM request timed out after {_config.TimeoutSeconds}s");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "LLM network error: {Message}", ex.Message);
            return Result<LlmResponse>.Fail($"Network error: {ex.Message}");
        }
        catch (LlmContextExceededException ex)
        {
            _logger.LogWarning("LLM context is full for model {Model}", modelName);
            return Result<LlmResponse>.Fail(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "LLM invalid operation: {Message}", ex.Message);
            return Result<LlmResponse>.Fail($"Invalid operation: {ex.Message}");
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "LLM JSON error: {Message}", ex.Message);
            return Result<LlmResponse>.Fail($"JSON parsing error: {ex.Message}");
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "LLM invalid argument: {Message}", ex.Message);
            return Result<LlmResponse>.Fail($"Invalid argument: {ex.Message}");
        }
        // Let critical exceptions (OutOfMemoryException) propagate
    }

    /// <summary>
    /// Builds the chat options, carrying every sampling parameter the model is known to accept.
    /// Only the ones it has refused are left out — a model that rejects a custom temperature still
    /// gets our token cap and stop sequences, so the per-agent tuning survives wherever it can.
    /// </summary>
    private ChatOptions BuildChatOptions(string servedModelId, LlmRequest request)
    {
        var unsupported = _capabilities.GetUnsupported(servedModelId);
        var options = new ChatOptions { ModelId = servedModelId };

        if (!unsupported.HasFlag(SamplingParameter.Temperature))
            options.Temperature = (float)request.Parameters.Temperature;

        if (!unsupported.HasFlag(SamplingParameter.TopP))
            options.TopP = (float)request.Parameters.TopP;

        if (!unsupported.HasFlag(SamplingParameter.MaxOutputTokens))
            options.MaxOutputTokens = request.Parameters.MaxTokens;

        if (!unsupported.HasFlag(SamplingParameter.StopSequences) && request.Parameters.StopTokens.Count > 0)
            options.StopSequences = request.Parameters.StopTokens.ToList();

        if (request.Parameters.PresencePenalty is { } presence && !unsupported.HasFlag(SamplingParameter.PresencePenalty))
            options.PresencePenalty = (float)presence;

        if (request.Parameters.FrequencyPenalty is { } frequency && !unsupported.HasFlag(SamplingParameter.FrequencyPenalty))
            options.FrequencyPenalty = (float)frequency;

        if (request.Parameters.Seed is { } seed && !unsupported.HasFlag(SamplingParameter.Seed))
            options.Seed = seed;

        if (SupportsExtendedSampling)
        {
            var noReasoning = _config.LmStudio.DisableReasoning && !unsupported.HasFlag(SamplingParameter.ReasoningEffort);
            ApplyExtendedSampling(options, request.Parameters, unsupported, noReasoning);
        }

        return options;
    }

    /// <summary>
    /// <c>top_k</c>, <c>min_p</c> and <c>repeat_penalty</c> are not part of the OpenAI API: only servers built on
    /// llama.cpp (LM Studio) understand them. Sending them anywhere else would just earn a 400.
    /// </summary>
    private bool SupportsExtendedSampling => _config.Provider == LlmProviderType.LmStudio;

    /// <summary>
    /// Adds the non-OpenAI knobs to the request body. The SDK has no property for them, so they
    /// are patched onto the raw <see cref="OpenAI.Chat.ChatCompletionOptions"/> that
    /// Microsoft.Extensions.AI then fills with everything else (proven by ExtendedSamplingWireTests).
    /// With <paramref name="noReasoning"/>, also adds <c>reasoning_effort: "none"</c>, the one switch
    /// LM Studio honours to turn a model's reasoning off.
    /// </summary>
    private static void ApplyExtendedSampling(
        ChatOptions options, LlmParameters parameters, SamplingParameter unsupported, bool noReasoning)
    {
        var topK = unsupported.HasFlag(SamplingParameter.TopK) ? null : parameters.TopK;
        var repeatPenalty = unsupported.HasFlag(SamplingParameter.RepeatPenalty) ? null : parameters.RepeatPenalty;
        var minP = unsupported.HasFlag(SamplingParameter.MinP) ? null : parameters.MinP;
        if (topK is null && repeatPenalty is null && minP is null && !noReasoning)
            return;

        options.RawRepresentationFactory = _ =>
        {
            var raw = new OpenAI.Chat.ChatCompletionOptions();
#pragma warning disable SCME0001 // JsonPatch is the SDK's escape hatch for fields it does not model.
            if (topK is { } k)
                raw.Patch.Set("$.top_k"u8, k);

            if (repeatPenalty is { } penalty)
                raw.Patch.Set("$.repeat_penalty"u8, penalty);

            if (minP is { } p)
                raw.Patch.Set("$.min_p"u8, p);

            if (noReasoning)
                raw.Patch.Set("$.reasoning_effort"u8, "none");
#pragma warning restore SCME0001
            return raw;
        };
    }

    /// <summary>True for HTTP 400/422 — the model rejected a request parameter.</summary>
    private static bool IsUnsupportedParameterError(Exception ex)
        => ex is ClientResultException { Status: 400 or 422 };

    /// <summary>
    /// Calls the model, dropping a sampling parameter each time one is refused. The retry is gated
    /// on <see cref="ModelParameterCapabilities.Learn"/> returning true — i.e. only when we learned
    /// something new — so a model that keeps answering 400 surfaces its error instead of looping.
    /// What is learned is remembered process-wide, so the next agent gets it right immediately.
    /// </summary>
    private async Task<ChatResponse> GetResponseWithParamFallbackAsync(
        List<ChatMessage> messages, string servedModelId, LlmRequest request, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return await _chatClient.GetResponseAsync(
                    messages, BuildChatOptions(servedModelId, request), cancellationToken);
            }
            catch (Exception ex) when (IsUnsupportedParameterError(ex)
                && _capabilities.Learn(servedModelId, ex.Message))
            {
                // Learned which parameter is unwelcome — rebuild the request without it.
            }
            catch (Exception ex) when (ex is not LlmContextExceededException && LlmContextExceededException.Matches(ex))
            {
                throw new LlmContextExceededException(ex);
            }
        }
    }

    /// <summary>
    /// Structured output with a native strict JSON schema (via <c>ChatOptions.ResponseFormat</c>,
    /// derived from <typeparamref name="T"/>). Small local models often ignore the schema, so on
    /// any failure we fall back to the shared tolerant prompt-based path.
    /// </summary>
    public async Task<Result<T>> GenerateStructuredAsync<T>(
        LlmRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var modelName = ResolveModelName(request);

        try
        {
            var servedModelId = await ResolveServedModelIdAsync(modelName, cancellationToken);

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, request.SystemPrompt),
                new(ChatRole.User, request.UserPrompt)
            };

            var options = BuildChatOptions(servedModelId, request);
            var cut = false;

            try
            {
                var typed = await _chatClient.GetResponseAsync<T>(messages, options, cancellationToken: cancellationToken);
                LlmUsage.Record(request, typed.Usage?.InputTokenCount, typed.Usage?.OutputTokenCount);
                if (typed.TryGetResult(out var value))
                    return Result<T>.Ok(value);

                cut = typed.FinishReason == ChatFinishReason.Length
                      || (request.Parameters.MaxTokens > 0 && typed.Usage?.OutputTokenCount >= request.Parameters.MaxTokens);

                // Native call succeeded but the payload wasn't parseable as T — try tolerant parse,
                // once any reasoning block left in the text is out of the way.
                if (StructuredLlm.TryDeserialize<T>(ThinkTagFilter.Strip(typed.Text), out var parsed))
                    return Result<T>.Ok(parsed!);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Native structured output failed; falling back to tolerant prompt path");
            }

            // Fallback: schema-in-prompt + tolerant parse + retry, over this adapter's GenerateAsync.
            // Logged at Information: the fallback puts the schema in the system prompt, which
            // costs the shared prefix its cache (design 2.E) — worth seeing when it happens.
            _logger.LogInformation(
                "Structured output for {Type} on {Model} fell back to the schema-in-prompt path",
                typeof(T).Name, modelName);
            return await StructuredLlm.GenerateViaPromptAsync<T>(this, request, cancellationToken, cut);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result<T>.Fail("Request cancelled");
        }
    }

    /// <summary>
    /// Streams the response incrementally, yielding text fragments as the model produces them.
    /// Exceptions (network, timeout, cancellation) propagate to the consumer.
    /// </summary>
    public async IAsyncEnumerable<string> GenerateStreamingAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var modelName = ResolveModelName(request);
        _logger.LogInformation("Streaming with model {Model} via {Provider}", modelName, _config.Provider);

        var servedModelId = await ResolveServedModelIdAsync(modelName, cancellationToken);

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, request.SystemPrompt),
            new(ChatRole.User, request.UserPrompt)
        };

        // A reasoning block must never reach the reader, even when its tags are split across chunks.
        var thinkFilter = new ThinkTagFilter();
        await foreach (var chunk in StreamWithParamFallbackAsync(messages, servedModelId, request, cancellationToken)
            .WithCancellation(cancellationToken))
        {
            var visible = thinkFilter.Push(chunk);
            if (visible.Length > 0)
                yield return visible;
        }

        var tail = thinkFilter.Flush();
        if (tail.Length > 0)
            yield return tail;
    }

    /// <summary>
    /// Streams, re-streaming without the offending parameter whenever the model refuses one on the
    /// first chunk. Only a rejection before any text has been yielded can be retried — past that
    /// point a new stream would duplicate what the reader already saw. Only a finally (never a
    /// catch) may wrap a yield, so the first MoveNext is driven manually.
    /// </summary>
    private async IAsyncEnumerable<string> StreamWithParamFallbackAsync(
        List<ChatMessage> messages, string servedModelId, LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            var enumerator = _chatClient
                .GetStreamingResponseAsync(messages, BuildChatOptions(servedModelId, request), cancellationToken)
                .GetAsyncEnumerator(cancellationToken);

            var first = true;
            var learned = false;
            try
            {
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync();
                    }
                    catch (Exception ex) when (first && IsUnsupportedParameterError(ex)
                        && _capabilities.Learn(servedModelId, ex.Message))
                    {
                        learned = true;
                        break;
                    }
                    catch (Exception ex) when (LlmContextExceededException.Matches(ex))
                    {
                        throw new LlmContextExceededException(ex);
                    }

                    if (!moved)
                        yield break;

                    first = false;

                    // The server reports the token count in the stream's last update.
                    foreach (var usage in enumerator.Current.Contents.OfType<UsageContent>())
                        LlmUsage.Record(request, usage.Details.InputTokenCount, usage.Details.OutputTokenCount);

                    if (!string.IsNullOrEmpty(enumerator.Current.Text))
                        yield return enumerator.Current.Text;
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }

            if (!learned)
                yield break;
        }
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        // For a local provider, "healthy" means the service endpoint is reachable — no
        // specific model needs to be loaded. (IsRunningAsync handles its own errors.)
        if (_lifecycleManager is not null)
            return await _lifecycleManager.IsRunningAsync(cancellationToken);

        try
        {
            var messages = new List<ChatMessage>
            {
                new(ChatRole.User, "ping")
            };
            var options = new ChatOptions { MaxOutputTokens = 1 };
            var response = await _chatClient.GetResponseAsync(messages, options, cancellationToken);
            return !string.IsNullOrEmpty(response.Text);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // User cancellation - still unhealthy
            return false;
        }
        catch (HttpRequestException)
        {
            // Network error - unhealthy
            return false;
        }
        catch (InvalidOperationException)
        {
            // Client not properly initialized - unhealthy
            return false;
        }
        catch (TimeoutException)
        {
            // Timeout - unhealthy
            return false;
        }
        // Let critical exceptions propagate - they indicate serious issues
    }

    /// <summary>
    /// Résout le nom du modèle à utiliser pour une requête donnée.
    /// Priorité : métadonnée "llm.model" > routing par AgentType > DefaultModel.
    /// </summary>
    private string ResolveModelName(LlmRequest request)
    {
        if (request.Metadata.TryGetValue(ModelMetadataKey, out var explicitModel)
            && explicitModel is string modelStr
            && !string.IsNullOrEmpty(modelStr))
        {
            return modelStr;
        }

        if (request.Metadata.TryGetValue(AgentTypeMetadataKey, out var agentTypeObj)
            && agentTypeObj is AgentType agentType)
        {
            return _config.ResolveModel(agentType);
        }

        return _config.DefaultModel;
    }

    public async Task<IReadOnlyList<LlmModelInfo>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        if (_lifecycleManager is null)
            return Array.Empty<LlmModelInfo>();

        return await _lifecycleManager.ListModelsAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loadLock.Dispose();
    }
}
