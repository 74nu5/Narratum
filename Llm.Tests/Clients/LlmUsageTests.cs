using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.AI;
using NSubstitute;
using Narratum.Llm.Clients;
using Narratum.Llm.Configuration;
using Narratum.Orchestration.Llm;
using Xunit;

namespace Narratum.Llm.Tests.Clients;

/// <summary>
/// Token counts for the Expert speed display: a request carrying an <see cref="LlmUsage"/> gets it
/// filled by the adapter, whether the answer is plain or streamed. No server involved.
/// </summary>
public sealed class LlmUsageTests
{
    [Fact]
    public void Add_SumsReportsAndIgnoresEmptyOnes()
    {
        var usage = new LlmUsage();

        usage.Add(0, 0);
        usage.HasData.Should().BeFalse("a silent server must not look like a zero-token answer");

        usage.Add(800, 120);
        usage.Add(800, 30);

        usage.HasData.Should().BeTrue();
        usage.PromptTokens.Should().Be(1600);
        usage.CompletionTokens.Should().Be(150);
    }

    [Fact]
    public async Task PlainAnswer_FillsTheRequestsCounter()
    {
        var chat = Substitute.For<IChatClient>();
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Aucune incohérence"))
            {
                Usage = new UsageDetails { InputTokenCount = 808, OutputTokenCount = 8 },
            });
        var usage = new LlmUsage();

        await Adapter(chat).GenerateAsync(Request(usage));

        usage.PromptTokens.Should().Be(808);
        usage.CompletionTokens.Should().Be(8);
    }

    [Fact]
    public async Task Stream_FillsTheCounterFromItsLastUpdate()
    {
        var chat = Substitute.For<IChatClient>();
        chat.GetStreamingResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Updates());
        var usage = new LlmUsage();

        var text = new List<string>();
        await foreach (var chunk in Adapter(chat).GenerateStreamingAsync(Request(usage)))
            text.Add(chunk);

        string.Concat(text).Should().Be("La silhouette se retourne.");
        usage.PromptTokens.Should().Be(826);
        usage.CompletionTokens.Should().Be(335);

        static async IAsyncEnumerable<ChatResponseUpdate> Updates([EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "La silhouette ");
            yield return new ChatResponseUpdate(ChatRole.Assistant, "se retourne.");
            yield return new ChatResponseUpdate
            {
                Contents = [new UsageContent(new UsageDetails { InputTokenCount = 826, OutputTokenCount = 335 })],
            };
        }
    }

    [Fact]
    public async Task RequestWithoutCounter_IsServedAsBefore()
    {
        var chat = Substitute.For<IChatClient>();
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"))
            {
                Usage = new UsageDetails { InputTokenCount = 1, OutputTokenCount = 1 },
            });

        var result = await Adapter(chat).GenerateAsync(Request(usage: null));

        result.Should().BeOfType<Narratum.Core.Result<LlmResponse>.Success>();
    }

    private static ChatClientLlmAdapter Adapter(IChatClient chat)
        => new(chat, new LlmClientConfig { Provider = LlmProviderType.LmStudio, DefaultModel = "m" });

    private static LlmRequest Request(LlmUsage? usage)
    {
        var metadata = new Dictionary<string, object> { [ChatClientLlmAdapter.ModelMetadataKey] = "m" };
        if (usage is not null)
            metadata[LlmUsage.MetadataKey] = usage;
        return new LlmRequest("système", "utilisateur", LlmParameters.Default, metadata);
    }
}
