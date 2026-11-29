using FluentAssertions;
using Moq;
using Narratum.Orchestration.Llm;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>Foundry Local can be switched off: its catalogue starts the service (several seconds).</summary>
public sealed class ModelCatalogServiceTests
{
    [Fact]
    public async Task Disabled_OffersNoFoundryModel_AndNeverAsksTheClient()
    {
        var client = new Mock<ILlmClient>(MockBehavior.Strict);
        var catalog = new ModelCatalogService(foundryEnabled: false);

        (await catalog.GetModelsAsync(client.Object)).Should().BeEmpty();
        catalog.FoundryEnabled.Should().BeFalse();
        client.VerifyNoOtherCalls();
    }
}
