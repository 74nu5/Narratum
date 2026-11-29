using FluentAssertions;
using Narratum.Llm.LmStudio;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// What the composer tells the author about LM Studio (decision D6): the author loads the models,
/// Narratum checks and gives the command. Read from a fake catalogue, never a real server.
/// </summary>
public sealed class LmStudioStateTests
{
    private const string Writer = "lmstudio:cydonia-24b-v4.3";
    private const string Analyst = "lmstudio:huihui-qwen3.8-27b-abliterated";

    private static async Task<LmStudioState> StateWithAsync(params LmStudioModel[] models)
    {
        var state = new LmStudioState(new FakeCatalog(new LmStudioCatalogResult(true, models)));
        await state.GetCatalogAsync();
        return state;
    }

    private static LmStudioModel Cydonia(bool loaded) => new("cydonia-24b-v4.3", "Cydonia 24B", "llm", IsLoaded: loaded);

    private static LmStudioModel Huihui(bool loaded, string? reasoning = null) => new(
        "huihui-qwen3.8-27b-abliterated", "Huihui Qwen3.8 27B", "llm", IsLoaded: loaded,
        ReasoningDefault: reasoning, ReasoningOptions: reasoning is null ? [] : ["off", "on"]);

    [Fact]
    public async Task BothLoaded_NothingToSay()
    {
        var state = await StateWithAsync(Cydonia(loaded: true), Huihui(loaded: true));

        state.Check(Writer, Analyst).Should().BeEmpty();
    }

    [Fact]
    public async Task WriterNotLoaded_GivesTheGpuCommand()
    {
        var state = await StateWithAsync(Cydonia(loaded: false));

        state.Check(Writer, null).Should().ContainSingle()
            .Which.Command.Should().Be("lms load cydonia-24b-v4.3 --gpu max --context-length 8192");
    }

    [Fact]
    public async Task AnalystNotLoaded_GivesTheCpuCommand()
    {
        var state = await StateWithAsync(Cydonia(loaded: true), Huihui(loaded: false));

        state.Check(Writer, Analyst).Should().ContainSingle()
            .Which.Command.Should().Be("lms load huihui-qwen3.8-27b-abliterated --gpu off --context-length 16384");
    }

    [Fact]
    public async Task AnalystSameAsWriter_IsCheckedOnce()
    {
        var state = await StateWithAsync(Cydonia(loaded: false));

        state.Check(Writer, Writer).Should().ContainSingle().Which.Command.Should().Contain("--gpu max");
    }

    [Fact]
    public async Task AnalystThatReasonsByDefault_IsFlagged()
    {
        var state = await StateWithAsync(Cydonia(loaded: true), Huihui(loaded: true, reasoning: "on"));

        var advice = state.Check(Writer, Analyst).Should().ContainSingle().Subject;
        advice.Message.Should().StartWith("L'analyste (Huihui Qwen3.8 27B) raisonne par défaut");
        advice.Command.Should().BeNull("it is a setting in LM Studio, not a command");
    }

    [Fact]
    public async Task Reasoning_IsNotFlagged_WhenNarratumTurnsItOffItself()
    {
        var state = new LmStudioState(
            new FakeCatalog(new LmStudioCatalogResult(true, [Cydonia(loaded: true), Huihui(loaded: true, reasoning: "on")])),
            new Narratum.Llm.Configuration.LmStudioConfig { DisableReasoning = true });
        await state.GetCatalogAsync();

        state.Check(Writer, Analyst).Should().BeEmpty();
    }

    [Fact]
    public async Task WriterLoadedUnderAnAlias_IsFlagged()
    {
        var state = await StateWithAsync(
            Cydonia(loaded: true) with { LoadedIdentifier = "cydonia-writer" });

        var advice = state.Check(Writer, null).Should().ContainSingle().Subject;
        advice.Message.Should().Contain("alias « cydonia-writer »");
        advice.Command.Should().Be("lms unload cydonia-writer");
    }

    [Fact]
    public async Task ModelsOutsideLmStudio_OrUnknownLoadState_AreNotChecked()
    {
        var state = await StateWithAsync(new LmStudioModel("cydonia-24b-v4.3", "Cydonia 24B", IsLoaded: null));

        state.Check(Writer, "phi-4-mini").Should().BeEmpty();
        state.Check("azure:https://x.openai.azure.com/::gpt-4o", null).Should().BeEmpty();
    }

    [Fact]
    public void Short_NamesTheModelWithoutItsAddress()
    {
        ModelDisplay.Short(Writer).Should().Be("🖥 cydonia-24b-v4.3");
        ModelDisplay.Short("phi-4-mini").Should().Be("💻 phi-4-mini");
        ModelDisplay.Short(null).Should().BeEmpty();
    }

    private sealed class FakeCatalog(LmStudioCatalogResult result) : ILmStudioCatalog
    {
        public Task<LmStudioCatalogResult> GetModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }
}
