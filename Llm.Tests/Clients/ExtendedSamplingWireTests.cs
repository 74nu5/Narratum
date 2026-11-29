using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using Xunit;

namespace Narratum.Llm.Tests.Clients;

/// <summary>
/// Proves, without any network or model, that non-OpenAI sampling knobs (<c>top_k</c>,
/// <c>repeat_penalty</c>) reach the request body when patched onto the raw
/// <see cref="ChatCompletionOptions"/> through Microsoft.Extensions.AI's
/// <see cref="ChatOptions.RawRepresentationFactory"/>. LM Studio accepts both; the OpenAI API has
/// no field for them, so this is the only way through the SDK.
/// </summary>
public sealed class ExtendedSamplingWireTests
{
    [Fact]
    public async Task PatchedRawOptions_AddTopKAndRepeatPenalty_ToTheRequestBody()
    {
        var handler = new CapturingHandler();
        var chat = CreateChatClient(handler);

        var options = new ChatOptions
        {
            Temperature = 0.7f,
            RawRepresentationFactory = _ =>
            {
                var raw = new ChatCompletionOptions();
#pragma warning disable SCME0001 // JsonPatch is the SDK's documented escape hatch for extra body fields.
                raw.Patch.Set("$.top_k"u8, 40);
                raw.Patch.Set("$.repeat_penalty"u8, 1.1);
#pragma warning restore SCME0001
                return raw;
            },
        };

        await chat.GetResponseAsync("Bonjour", options);

        handler.LastUri.Should().Be("http://localhost:1234/v1/chat/completions");

        using var body = JsonDocument.Parse(handler.LastBody!);
        body.RootElement.GetProperty("top_k").GetInt32().Should().Be(40);
        body.RootElement.GetProperty("repeat_penalty").GetDouble().Should().Be(1.1);
        body.RootElement.GetProperty("temperature").GetDouble().Should().BeApproximately(0.7, 0.001);
    }

    [Fact]
    public async Task PatchedRawOptions_ReachTheBody_WhenStreamingToo()
    {
        var handler = new CapturingHandler { Streaming = true };
        var chat = CreateChatClient(handler);

        var options = new ChatOptions
        {
            RawRepresentationFactory = _ =>
            {
                var raw = new ChatCompletionOptions();
#pragma warning disable SCME0001
                raw.Patch.Set("$.repeat_penalty"u8, 1.15);
#pragma warning restore SCME0001
                return raw;
            },
        };

        await foreach (var _ in chat.GetStreamingResponseAsync("Bonjour", options))
        {
        }

        using var body = JsonDocument.Parse(handler.LastBody!);
        body.RootElement.GetProperty("repeat_penalty").GetDouble().Should().Be(1.15);
        body.RootElement.GetProperty("stream").GetBoolean().Should().BeTrue();
    }

    private static IChatClient CreateChatClient(HttpMessageHandler handler)
    {
        var client = new OpenAIClient(
            new ApiKeyCredential("lm-studio"),
            new OpenAIClientOptions
            {
                Endpoint = new Uri("http://localhost:1234/v1"),
                Transport = new HttpClientPipelineTransport(new HttpClient(handler)),
            });
        return client.GetChatClient("test-model").AsIChatClient();
    }

    /// <summary>Records the request body and answers like an OpenAI-compatible server would.</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public bool Streaming { get; init; }

        public string? LastBody { get; private set; }

        public string? LastUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.LastUri = request.RequestUri?.ToString();
            this.LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            var content = this.Streaming
                ? new StringContent(
                    "data: {\"id\":\"c\",\"object\":\"chat.completion.chunk\",\"created\":0,\"model\":\"test-model\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":null}]}\n\n"
                    + "data: {\"id\":\"c\",\"object\":\"chat.completion.chunk\",\"created\":0,\"model\":\"test-model\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n"
                    + "data: [DONE]\n\n",
                    Encoding.UTF8, "text/event-stream")
                : new StringContent(
                    "{\"id\":\"c\",\"object\":\"chat.completion\",\"created\":0,\"model\":\"test-model\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1,\"total_tokens\":2}}",
                    Encoding.UTF8, "application/json");

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }
}
