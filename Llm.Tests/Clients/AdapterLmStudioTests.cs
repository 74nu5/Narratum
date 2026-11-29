using FluentAssertions;
using Microsoft.Extensions.AI;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Narratum.Core;
using Narratum.Llm.Clients;
using Narratum.Llm.Configuration;
using Narratum.Orchestration.Llm;
using Xunit;

namespace Narratum.Llm.Tests.Clients;

/// <summary>
/// What the adapter sends to LM Studio, and how it reports a full context — all against a
/// substituted chat client, never a model.
/// </summary>
public sealed class AdapterLmStudioTests
{
    private static readonly LlmParameters Extended = LlmParameters.Default with
    {
        TopK = 40,
        RepeatPenalty = 1.1,
        PresencePenalty = 0.2,
        FrequencyPenalty = 0.3,
        Seed = 42,
    };

    [Fact]
    public async Task LmStudio_GetsTheExtendedKnobs_ThroughTheRawOptions()
    {
        ChatOptions? sent = null;
        var chat = Respond("ok", o => sent = o);
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        await adapter.GenerateAsync(Request(Extended));

        sent!.RawRepresentationFactory.Should().NotBeNull("top_k and repeat_penalty travel as patched body fields");
        sent.PresencePenalty.Should().Be(0.2f);
        sent.FrequencyPenalty.Should().Be(0.3f);
        sent.Seed.Should().Be(42);
    }

    [Theory]
    [InlineData(LlmProviderType.AzureFoundry)]
    [InlineData(LlmProviderType.FoundryLocal)]
    public async Task OtherProviders_NeverGetTheNonOpenAiKnobs(LlmProviderType provider)
    {
        ChatOptions? sent = null;
        var chat = Respond("ok", o => sent = o);
        var adapter = Adapter(chat, provider);

        await adapter.GenerateAsync(Request(Extended));

        sent!.RawRepresentationFactory.Should().BeNull("Azure and Foundry would answer 400 to top_k / repeat_penalty");
        sent.PresencePenalty.Should().Be(0.2f, "presence, frequency and seed are standard OpenAI fields");
    }

    [Fact]
    public async Task LmStudio_BodyCarriesTopKMinPAndRepeatPenalty()
    {
        ChatOptions? sent = null;
        var chat = Respond("ok", o => sent = o);
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        await adapter.GenerateAsync(Request(Extended with { MinP = 0.08 }));

        var raw = (OpenAI.Chat.ChatCompletionOptions)sent!.RawRepresentationFactory!(chat)!;
        var body = System.ClientModel.Primitives.ModelReaderWriter.Write(raw).ToString();
        body.Should().Contain("\"top_k\":40").And.Contain("\"repeat_penalty\":1.1").And.Contain("\"min_p\":0.08");
    }

    [Fact]
    public async Task MinPAlone_StillGoesThroughTheRawOptions()
    {
        ChatOptions? sent = null;
        var chat = Respond("ok", o => sent = o);
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        await adapter.GenerateAsync(Request(LlmParameters.Default with { MinP = 0.05 }));

        sent!.RawRepresentationFactory.Should().NotBeNull();
    }

    [Fact]
    public async Task NoExtendedKnob_AndReasoningLeftAlone_NoRawOptions()
    {
        ChatOptions? sent = null;
        var chat = Respond("ok", o => sent = o);
        var adapter = Adapter(chat, LlmProviderType.LmStudio, disableReasoning: false);

        await adapter.GenerateAsync(Request(LlmParameters.Default));

        sent!.RawRepresentationFactory.Should().BeNull();
    }

    [Fact]
    public async Task LmStudio_TurnsReasoningOffByDefault()
    {
        // Measured on 29/11/2026: reasoning_effort "none" is the one field LM Studio honours
        // (Huihui 27B: 51 → 2 tokens for a one-word answer); Cydonia accepts it without effect.
        ChatOptions? sent = null;
        var chat = Respond("ok", o => sent = o);
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        await adapter.GenerateAsync(Request(LlmParameters.Default));

        var raw = (OpenAI.Chat.ChatCompletionOptions)sent!.RawRepresentationFactory!(chat)!;
        System.ClientModel.Primitives.ModelReaderWriter.Write(raw).ToString()
            .Should().Contain("\"reasoning_effort\":\"none\"");
    }

    [Fact]
    public async Task ReasoningBlock_IsStrippedFromTheAnswer()
    {
        var chat = Respond("<think>je réfléchis</think>Livia ouvre la porte.", _ => { });
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        var result = await adapter.GenerateAsync(Request(LlmParameters.Default));

        result.Should().BeOfType<Result<LlmResponse>.Success>()
            .Which.Value.Content.Should().Be("Livia ouvre la porte.");
    }

    [Fact]
    public async Task FullContext_GivesTheAuthorAClearMessage()
    {
        var chat = Substitute.For<IChatClient>();
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException(
                "Engine protocol predict stream returned an error: {\"code\":500,\"message\":\"Context size has been exceeded.\"}"));
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        var result = await adapter.GenerateAsync(Request(LlmParameters.Default));

        result.Should().BeOfType<Result<LlmResponse>.Failure>()
            .Which.Message.Should().StartWith("Le contexte du modèle est saturé");
    }

    [Fact]
    public async Task FullContext_WhileStreaming_ThrowsTheDedicatedException()
    {
        var chat = Substitute.For<IChatClient>();
        chat.GetStreamingResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Failing());
        var adapter = Adapter(chat, LlmProviderType.LmStudio);

        var act = async () =>
        {
            await foreach (var _ in adapter.GenerateStreamingAsync(Request(LlmParameters.Default)))
            {
            }
        };

        await act.Should().ThrowAsync<LlmContextExceededException>();

        static async IAsyncEnumerable<ChatResponseUpdate> Failing()
        {
            await Task.Yield();
            throw new InvalidOperationException("Context size has been exceeded.");
#pragma warning disable CS0162 // Unreachable: the iterator only has to fail on its first move.
            yield break;
#pragma warning restore CS0162
        }
    }

    [Theory]
    [InlineData("Context size has been exceeded.", true)]
    [InlineData("{\"error\":{\"code\":\"context_length_exceeded\"}}", true)]
    [InlineData("This model's maximum context length is 8192 tokens", true)]
    [InlineData("Model not loaded", false)]
    public void ContextErrors_AreRecognised(string message, bool expected)
        => LlmContextExceededException.Matches(new Exception(message)).Should().Be(expected);

    private static ChatClientLlmAdapter Adapter(IChatClient chat, LlmProviderType provider, bool disableReasoning = true)
        => new(chat, new LlmClientConfig
        {
            Provider = provider,
            DefaultModel = "m",
            LmStudio = new LmStudioConfig { DisableReasoning = disableReasoning },
        });

    private static LlmRequest Request(LlmParameters parameters)
        => new("système", "utilisateur", parameters, new Dictionary<string, object> { [ChatClientLlmAdapter.ModelMetadataKey] = "m" });

    private static IChatClient Respond(string text, Action<ChatOptions> capture)
    {
        var chat = Substitute.For<IChatClient>();
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capture(call.ArgAt<ChatOptions>(1));
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
            });
        return chat;
    }
}
