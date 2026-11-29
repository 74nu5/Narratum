using FluentAssertions;
using Narratum.Llm.LmStudio;
using Xunit;

namespace Narratum.Llm.Tests.LmStudio;

public sealed class LmStudioModelRefTests
{
    [Fact]
    public void ComposeAndParse_RoundTrip()
    {
        var id = LmStudioModelRef.Compose("cydonia-24b-v4.3");

        id.Should().Be("lmstudio:cydonia-24b-v4.3");
        LmStudioModelRef.IsLmStudioModel(id).Should().BeTrue();
        LmStudioModelRef.Parse(id).Should().Be("cydonia-24b-v4.3");
    }

    [Theory]
    [InlineData("phi-4-mini")]
    [InlineData("azure:https://x.openai.azure.com::gpt-5-mini")]
    [InlineData(null)]
    public void OtherIds_AreNotLmStudio(string? id)
        => LmStudioModelRef.IsLmStudioModel(id).Should().BeFalse();

    [Fact]
    public void EmptyKey_IsRejected()
        => FluentActions.Invoking(() => LmStudioModelRef.Parse("lmstudio:")).Should().Throw<InvalidOperationException>();
}
