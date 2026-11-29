using System.Net;
using System.Text;
using FluentAssertions;
using Narratum.Llm.Configuration;
using Narratum.Llm.LmStudio;
using Xunit;

namespace Narratum.Llm.Tests.LmStudio;

/// <summary>
/// The catalogue is read without ever touching a real server: a fake HTTP handler answers each
/// URL. LM Studio's documentation names the fields but not the envelope, so every likely shape
/// is covered.
/// </summary>
public sealed class LmStudioCatalogTests
{
    private const string NativeUrl = "http://localhost:1234/api/v1/models";
    private const string OpenAiUrl = "http://localhost:1234/v1/models";

    [Fact]
    public async Task NativeCatalogue_GivesLoadStateContextAndSize()
    {
        var catalog = Create(new()
        {
            [NativeUrl] = """
                {"models":[
                  {"type":"llm","key":"cydonia-24b-v4.3","display_name":"Cydonia 24B v4.3","params_string":"24B",
                   "quantization":{"name":"Q4_K_M","bits_per_weight":4},"size_bytes":15390000000,"max_context_length":32768,
                   "loaded_instances":[{"id":"cydonia-24b-v4.3","config":{"context_length":8192}}]},
                  {"type":"llm","key":"huihui-qwen3.8-27b","display_name":"Huihui Qwen3.8 27B","loaded_instances":[]},
                  {"type":"embedding","key":"text-embedding-nomic-embed-text-v1.5","loaded_instances":[]}
                ]}
                """,
        });

        var result = await catalog.GetModelsAsync();

        result.IsReachable.Should().BeTrue();
        result.Models.Should().HaveCount(3);

        var cydonia = result.Models[0];
        cydonia.Key.Should().Be("cydonia-24b-v4.3");
        cydonia.DisplayName.Should().Be("Cydonia 24B v4.3");
        cydonia.ParamsString.Should().Be("24B");
        cydonia.Quantization.Should().Be("Q4_K_M");
        cydonia.MaxContextLength.Should().Be(32768);
        cydonia.IsLoaded.Should().BeTrue();
        cydonia.LoadedContextLength.Should().Be(8192);

        result.Models[1].IsLoaded.Should().BeFalse();
        result.Models[2].IsTextModel.Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"data":[{"key":"m1"}]}""")]
    [InlineData("""[{"key":"m1"}]""")]
    [InlineData("""{"models":[{"id":"m1"}]}""")]
    public async Task AcceptsEveryLikelyEnvelope(string payload)
    {
        var catalog = Create(new() { [NativeUrl] = payload });

        var result = await catalog.GetModelsAsync();

        result.Models.Should().ContainSingle().Which.Key.Should().Be("m1");
    }

    [Fact]
    public void Reasoning_IsReadFromTheCapabilities()
    {
        // Shape observed on LM Studio's /api/v1/models on 29/11/2026.
        var models = LmStudioCatalog.Parse("""
            {"models":[
              {"type":"llm","key":"cydonia-24b-v4.3","display_name":"Cydonia 24B","loaded_instances":[],
               "capabilities":{"vision":false,"trained_for_tool_use":false}},
              {"type":"llm","key":"huihui-qwen3.8-27b-abliterated","display_name":"Huihui Qwen3.8 27B","loaded_instances":[],
               "capabilities":{"vision":true,"trained_for_tool_use":true,
                               "reasoning":{"allowed_options":["off","on"],"default":"on"}}},
              {"type":"llm","key":"deepseek-r1","display_name":"DeepSeek R1","loaded_instances":[],
               "capabilities":{"reasoning":{"allowed_options":["on"],"default":"on"}}}
            ]}
            """)!;

        models[0].ReasoningDefault.Should().BeNull();
        models[0].ReasonsByDefault.Should().BeFalse();

        models[1].ReasoningDefault.Should().Be("on");
        models[1].ReasoningOptions.Should().Equal("off", "on");
        models[1].ReasonsByDefault.Should().BeTrue();

        models[2].ReasonsByDefault.Should().BeFalse("its reasoning can't be turned off, so there is nothing to suggest");
    }

    [Fact]
    public void LoadedInstanceId_TellsAKeyFromAnAlias()
    {
        var models = LmStudioCatalog.Parse("""
            {"models":[
              {"type":"llm","key":"cydonia-24b-v4.3","display_name":"Cydonia","loaded_instances":[{"id":"cydonia-24b-v4.3","config":{"context_length":8192}}]},
              {"type":"llm","key":"thedrummer_cydonia-24b-v4.3","display_name":"Cydonia IQ3_XXS","loaded_instances":[{"id":"cydonia-writer","config":{"context_length":8192}}]},
              {"type":"llm","key":"huihui","display_name":"Huihui","loaded_instances":[]}
            ]}
            """)!;

        models[0].LoadedIdentifier.Should().Be("cydonia-24b-v4.3");
        models[0].IsLoadedUnderAlias.Should().BeFalse();
        models[1].LoadedIdentifier.Should().Be("cydonia-writer");
        models[1].IsLoadedUnderAlias.Should().BeTrue();
        models[1].LoadedContextLength.Should().Be(8192);
        models[2].IsLoaded.Should().BeFalse();
        models[2].LoadedIdentifier.Should().BeNull();
    }

    [Fact]
    public async Task LegacyStateField_IsUnderstood()
    {
        var catalog = Create(new() { [NativeUrl] = """{"data":[{"id":"m1","state":"loaded"},{"id":"m2","state":"not-loaded"}]}""" });

        var result = await catalog.GetModelsAsync();

        result.Models[0].IsLoaded.Should().BeTrue();
        result.Models[1].IsLoaded.Should().BeFalse();
    }

    [Fact]
    public async Task FallsBackToTheOpenAiList_WhenTheNativeApiIsMissing()
    {
        // No native endpoint: the OpenAI list has ids only, so the load state stays unknown.
        var catalog = Create(new() { [OpenAiUrl] = """{"object":"list","data":[{"id":"cydonia-24b-v4.3","object":"model"}]}""" });

        var result = await catalog.GetModelsAsync();

        result.IsReachable.Should().BeTrue();
        result.Models.Should().ContainSingle().Which.IsLoaded.Should().BeNull();
    }

    [Fact]
    public async Task UnreachableServer_IsReported_NotThrown()
    {
        var catalog = new LmStudioCatalog(new HttpClient(new RefusingHandler()), new LmStudioConfig());

        var result = await catalog.GetModelsAsync();

        result.IsReachable.Should().BeFalse();
        result.Models.Should().BeEmpty();
        result.Error.Should().Contain("lms server start");
    }

    [Fact]
    public async Task DisabledInConfiguration_NeverCallsTheServer()
    {
        var handler = new RecordingHandler(new());
        var catalog = new LmStudioCatalog(new HttpClient(handler), new LmStudioConfig { Enabled = false });

        var result = await catalog.GetModelsAsync();

        result.IsReachable.Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("http://localhost:1234/v1", "http://localhost:1234")]
    [InlineData("http://localhost:1234/v1/", "http://localhost:1234")]
    [InlineData("http://192.168.1.10:1234", "http://192.168.1.10:1234")]
    public void ServerRoot_DropsTheOpenAiSuffix(string baseUrl, string expectedRoot)
        => new LmStudioConfig { BaseUrl = baseUrl }.ServerRoot.Should().Be(expectedRoot);

    private static LmStudioCatalog Create(Dictionary<string, string> responses)
        => new(new HttpClient(new RecordingHandler(responses)), new LmStudioConfig());

    /// <summary>Answers known URLs with their payload, anything else with 404.</summary>
    private sealed class RecordingHandler(Dictionary<string, string> responses) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Calls++;
            var url = request.RequestUri!.ToString();
            return Task.FromResult(responses.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>Behaves like a stopped server: the connection is refused.</summary>
    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("No connection could be made because the target machine actively refused it.");
    }
}
