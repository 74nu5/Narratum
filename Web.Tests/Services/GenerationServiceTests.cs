using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Narratum.Core;
using Narratum.Llm.Configuration;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Services;
using Narratum.Orchestration.Stages;
using Narratum.State;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

public class GenerationServiceTests
{
    private readonly Mock<IStoryRepository> _mockRepository;
    private readonly GenerationService _service;

    public GenerationServiceTests()
    {
        _mockRepository = new Mock<IStoryRepository>();

        // FullOrchestrationService is sealed, so it cannot be mocked.
        // Build a real instance backed by a mocked ILlmClient interface;
        // the validation-focused tests below never reach the LLM anyway.
        var llmClient = new Mock<ILlmClient>().Object;
        var orchestrator = new FullOrchestrationService(llmClient);

        var modelSelector = new ModelSelectionService(new LlmClientConfig
        {
            Provider = LlmProviderType.FoundryLocal,
            DefaultModel = "phi-4-mini",
            NarratorModel = "phi-4-mini"
        });

        _service = new GenerationService(
            orchestrator,
            _mockRepository.Object,
            modelSelector,
            new Mock<ILlmClient>().Object,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);
    }

    // A real ImageStorageService over a temp content root (the sealed type can't be mocked, and
    // image code only runs when an image model is selected — never in these tests).
    private static ImageStorageService CreateImageStorage()
    {
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.ContentRootPath).Returns(Path.GetTempPath());
        return new ImageStorageService(env.Object);
    }

    private static StoryCreationRequest CreateRequest(
        string worldName = "Test World",
        string genreStyle = "Fantasy",
        string? narrativeStyle = "Epic",
        params (string Name, string? Description)[] characters)
    {
        var chars = characters.Length > 0
            ? [.. characters]
            : new List<(string Name, string? Description)> { ("Hero", "A brave warrior") };

        return new StoryCreationRequest(
            WorldName: worldName,
            GenreStyle: genreStyle,
            Characters: chars,
            WorldDescription: "A magical realm",
            NarrativeStyle: narrativeStyle);
    }

    /// <summary>
    /// Builds a service whose universe repository knows a single universe, so the tests below can
    /// pit the run's frozen snapshot against the live universe.
    /// </summary>
    private GenerationService CreateServiceWithUniverse(Universe universe)
    {
        var universes = new Mock<IUniverseRepository>();
        universes
            .Setup(u => u.GetAsync(universe.UniverseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(universe);

        return new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini" }),
            new Mock<ILlmClient>().Object,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            universes.Object,
            NullLogger<GenerationService>.Instance);
    }

    private static Universe SampleUniverse(string name) => new(
        "univers-1", name, "Fantasy", "Version courante", null, "[]", "[]", null, null, DateTime.UtcNow);

    [Fact]
    public async Task StartRunAsync_FreezesThePrologueTheObjectiveAndTheRules_InTheRunsBible()
    {
        // One character: a run still needs one until lot 2 lifts that rule (decision Q2).
        var universe = SampleUniverse("Le Pont des Verriers") with
        {
            SerializedCharacters = """[{"Name":"Livia"}]""",
            Prologue = "Depuis cinq ans, le maître a disparu.",
            Objective = "Retrouver le maître.",
            NarratorRules = "Crier fissure le verre.",
        };
        var service = CreateServiceWithUniverse(universe);

        _mockRepository
            .Setup(r => r.CreateStoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<StoryState>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string slot, string _, string _, string _, StoryState _, string _, string _, CancellationToken _) =>
                Result<StoryMetadata>.Ok(new StoryMetadata(slot, "Le Pont des Verriers", "Fantasy", DateTime.UtcNow, 1)));
        _mockRepository
            .Setup(r => r.ListStoriesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        string? savedWorld = null;
        _mockRepository
            .Setup(r => r.SaveStoryWorldAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, json, _) => savedWorld = json)
            .Returns(Task.CompletedTask);

        var run = await service.StartRunAsync(universe.UniverseId);

        run.Should().BeOfType<Result<StoryRun>.Success>();
        var world = System.Text.Json.JsonSerializer.Deserialize<StoryWorld>(savedWorld!);
        world!.Prologue.Should().Be("Depuis cinq ans, le maître a disparu.");
        world.Objective.Should().Be("Retrouver le maître.");
        world.NarratorRules.Should().Be("Crier fissure le verre.");
    }

    [Fact]
    public async Task StartRunAsync_FreezesTheFullCharacterSheets_AndTheUniversesLists()
    {
        var sheets = new[]
        {
            new WorldCharacter("Ilse Varn", "Myope.", Playable: true, Aliases: ["l'apprentie"], Summary: "Apprentie.",
                Place: "La Tour", Secret: "Elle dessine en dormant.",
                Personality: new Dictionary<string, int> { ["pudeur"] = 90 },
                Appearance: new Dictionary<string, string> { ["haut"] = "pull gris" }),
        };
        var universe = SampleUniverse("La Tour") with
        {
            SerializedCharacters = System.Text.Json.JsonSerializer.Serialize(sheets),
            SerializedAppearanceFields = """["haut","bas"]""",
            SerializedPersonalityTraits = """["pudeur","volonté"]""",
        };
        var service = CreateServiceWithUniverse(universe);
        _mockRepository
            .Setup(r => r.CreateStoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<StoryState>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string slot, string _, string _, string _, StoryState _, string _, string _, CancellationToken _) =>
                Result<StoryMetadata>.Ok(new StoryMetadata(slot, "La Tour", "Fantasy", DateTime.UtcNow, 1)));
        _mockRepository.Setup(r => r.ListStoriesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        string? savedWorld = null;
        _mockRepository
            .Setup(r => r.SaveStoryWorldAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, json, _) => savedWorld = json)
            .Returns(Task.CompletedTask);

        await service.StartRunAsync(universe.UniverseId);

        var world = System.Text.Json.JsonSerializer.Deserialize<StoryWorld>(savedWorld!)!;
        world.Characters.Should().BeEquivalentTo(sheets, "a run keeps the whole sheet, not just the name and description");
        world.AppearanceFields.Should().Equal("haut", "bas");
        world.PersonalityTraits.Should().Equal("pudeur", "volonté");

        // Page 0 carries the run's starting register and scene (lots 3 and 7).
        _mockRepository.Verify(r => r.SavePageCharactersAsync(
            It.IsAny<string>(), 0, It.Is<string>(json => json.Contains("Ilse Varn") && json.Contains("\"FromUniverse\":true")),
            It.IsAny<CancellationToken>()), Times.Once);
        _mockRepository.Verify(r => r.SavePageSceneAsync(
            It.IsAny<string>(), 0, It.Is<string>(json => json.Contains("\"ElapsedMinutes\":0")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Ilse Varn", "Ilse Varn")]
    [InlineData("ilse varn", "Ilse Varn")]
    [InlineData(null, null)]
    public async Task StartRunAsync_PlaysAPlayableCharacter_OrNobody(string? asked, string? played)
    {
        var universe = SampleUniverse("La Tour") with
        {
            SerializedCharacters = """[{"Name":"Ilse Varn","Playable":true},{"Name":"Le Maître"}]""",
            NarrationPerson = "je",
        };
        var service = CreateServiceWithUniverse(universe);
        _mockRepository
            .Setup(r => r.CreateStoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<StoryState>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string slot, string _, string _, string _, StoryState _, string _, string _, CancellationToken _) =>
                Result<StoryMetadata>.Ok(new StoryMetadata(slot, "La Tour", "Fantasy", DateTime.UtcNow, 1)));
        _mockRepository.Setup(r => r.ListStoriesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        string? savedWorld = null;
        _mockRepository
            .Setup(r => r.SaveStoryWorldAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, json, _) => savedWorld = json)
            .Returns(Task.CompletedTask);

        var run = await service.StartRunAsync(universe.UniverseId, asked);

        run.Should().BeOfType<Result<StoryRun>.Success>();
        var world = System.Text.Json.JsonSerializer.Deserialize<StoryWorld>(savedWorld!)!;
        world.PlayedCharacter.Should().Be(played);
        world.NarrationPerson.Should().Be("je");
    }

    [Fact]
    public async Task StartRunAsync_RefusesACharacterThatIsNotPlayable()
    {
        var universe = SampleUniverse("La Tour") with { SerializedCharacters = """[{"Name":"Ilse Varn","Playable":true},{"Name":"Le Maître"}]""" };

        var run = await CreateServiceWithUniverse(universe).StartRunAsync(universe.UniverseId, "Le Maître");

        run.Should().BeOfType<Result<StoryRun>.Failure>().Which.Message.Should().Contain("n'est pas un personnage jouable");
    }

    [Fact]
    public async Task GetRunWorldAsync_PrefersTheSnapshotTakenWhenTheRunStarted()
    {
        // Retouching a universe must shape the next run, never rewrite what an existing one was
        // built on — so a run keeps writing against the setting it began with.
        var universe = SampleUniverse("Nom modifié depuis");
        var service = CreateServiceWithUniverse(universe);

        _mockRepository
            .Setup(r => r.GetStoryWorldAsync("slot-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync("""{"WorldName":"Nom d'origine","GenreStyle":"Fantasy"}""");
        _mockRepository
            .Setup(r => r.GetStoryUniverseAsync("slot-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(universe.UniverseId);

        var world = await service.GetRunWorldAsync("slot-1");

        world.Should().NotBeNull();
        world!.WorldName.Should().Be("Nom d'origine");
    }

    [Fact]
    public async Task GetRunWorldAsync_FallsBackToTheUniverse_WhenTheRunHasNoSnapshot()
    {
        var universe = SampleUniverse("Univers vivant");
        var service = CreateServiceWithUniverse(universe);

        _mockRepository
            .Setup(r => r.GetStoryWorldAsync("slot-2", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _mockRepository
            .Setup(r => r.GetStoryUniverseAsync("slot-2", It.IsAny<CancellationToken>()))
            .ReturnsAsync(universe.UniverseId);

        var world = await service.GetRunWorldAsync("slot-2");

        world.Should().NotBeNull();
        world!.WorldName.Should().Be("Univers vivant");
    }

    [Fact]
    public async Task GetRunWorldAsync_ReturnsNull_ForAStoryThatPredatesTheWorldBible()
    {
        _mockRepository
            .Setup(r => r.GetStoryWorldAsync("old-slot", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _mockRepository
            .Setup(r => r.GetStoryUniverseAsync("old-slot", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        (await _service.GetRunWorldAsync("old-slot")).Should().BeNull();
    }

    [Fact]
    public async Task CreateStoryAsync_WhenValidRequest_ReturnsSuccess()
    {
        // Arrange
        var slotName = "test-slot";
        var request = CreateRequest();

        _mockRepository
            .Setup(r => r.CreateStoryAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<StoryState>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<StoryMetadata>.Ok(new StoryMetadata(
                slotName,
                "Test World",
                "Fantasy",
                DateTime.UtcNow,
                1)));

        // Act
        var result = await _service.CreateStoryAsync(slotName, request);

        // Assert
        var success = result.Should().BeOfType<Result<string>.Success>().Subject;
        success.Value.Should().Be(slotName);

        _mockRepository.Verify(r => r.CreateStoryAsync(
            slotName,
            "Test World",
            "Fantasy",
            "Fantasy — Epic",
            It.IsAny<StoryState>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateStoryAsync_WhenEmptySlotName_ReturnsFailure()
    {
        // Arrange
        var request = CreateRequest();

        // Act
        var result = await _service.CreateStoryAsync("", request);

        // Assert
        var failure = result.Should().BeOfType<Result<string>.Failure>().Subject;
        failure.Message.Should().Contain("slot");

        _mockRepository.Verify(r => r.CreateStoryAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<StoryState>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateStoryAsync_WithNoCharacter_Succeeds_TheStoryInventsThem()
    {
        // Decision Q2: no minimum cast.
        var request = new StoryCreationRequest(
            WorldName: "Test",
            GenreStyle: "Fantasy",
            Characters: new List<(string Name, string? Description)>());
        _mockRepository
            .Setup(r => r.CreateStoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<StoryState>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<StoryMetadata>.Ok(new StoryMetadata("test-slot", "Test", "Fantasy", DateTime.UtcNow, 1)));

        var result = await _service.CreateStoryAsync("test-slot", request);

        result.Should().BeOfType<Result<string>.Success>();
    }

    [Fact]
    public async Task GenerateNextPageAsync_WhenEmptyIntent_ReturnsFailure()
    {
        // Arrange
        var slotName = "test-slot";

        // Act
        var result = await _service.GenerateNextPageAsync(slotName, "");

        // Assert
        var failure = result.Should().BeOfType<Result<PageInfo>.Failure>().Subject;
        failure.Message.Should().Contain("intention");

        _mockRepository.Verify(r => r.LoadLatestPageAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GenerateNextPageAsync_WhenIntentTooLong_ReturnsFailure()
    {
        // Arrange
        var slotName = "test-slot";
        var longIntent = new string('x', 1001);

        // Act
        var result = await _service.GenerateNextPageAsync(slotName, longIntent);

        // Assert
        var failure = result.Should().BeOfType<Result<PageInfo>.Failure>().Subject;
        failure.Message.Should().Contain("trop longue");
    }

    [Fact]
    public async Task GenerateNextPageAsync_WhenStoryNotFound_ReturnsFailure()
    {
        // Arrange
        var slotName = "nonexistent-slot";

        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Fail("Story not found"));

        // Act
        var result = await _service.GenerateNextPageAsync(slotName, "Valid intent");

        // Assert
        result.Should().BeOfType<Result<PageInfo>.Failure>();
    }

    [Fact]
    public async Task LoadPageAsync_WhenPageExists_ReturnsPageInfo()
    {
        // Arrange
        var slotName = "test-slot";
        var pageIndex = 1;
        var storyState = StoryState.Create(Id.New(), "Test World");

        _mockRepository
            .Setup(r => r.LoadPageAsync(slotName, pageIndex, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName,
                pageIndex,
                "Test narrative text",
                "Test intent",
                "phi-4-mini",
                DateTime.UtcNow,
                storyState)));

        // Act
        var result = await _service.LoadPageAsync(slotName, pageIndex);

        // Assert
        var success = result.Should().BeOfType<Result<PageInfo>.Success>().Subject;
        success.Value.PageIndex.Should().Be(pageIndex);
        success.Value.NarrativeText.Should().Be("Test narrative text");
    }

    [Fact]
    public async Task GetPageHistoryAsync_ReturnsPageIndices()
    {
        // Arrange
        var slotName = "test-slot";
        var expectedIndices = new List<int> { 0, 1, 2, 3 };

        _mockRepository
            .Setup(r => r.GetPageHistoryAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedIndices);

        // Act
        var result = await _service.GetPageHistoryAsync(slotName);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEquivalentTo(expectedIndices);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_YieldsEachChunkAndSavesTheConcatenatedText()
    {
        // Arrange
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World");

        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        string? savedText = null;
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1,
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, string, string, StoryState, CancellationToken>(
                (_, _, text, _, _, _, _) => savedText = text)
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            new FakeStreamingLlmClient("Once ", "upon ", "a time."),
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        var received = new List<string>();
        await foreach (var chunk in service.GenerateNextPageStreamingAsync(slotName, "Continue the story"))
            received.Add(chunk);

        // Assert
        received.Should().Equal("Once ", "upon ", "a time.");
        savedText.Should().Be("Once upon a time.");
        _mockRepository.Verify(r => r.SavePageAsync(slotName, 1, "Once upon a time.",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_NarratorNotes_StayHidden_AndReplaceTheSecretsAgent()
    {
        // Arrange — the narrator writes its page, the separator, then its notes (lot 9; Q14).
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World");
        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        string? savedText = null;
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1,
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, string, string, StoryState, CancellationToken>((_, _, text, _, _, _, _) => savedText = text)
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        string? savedSecrets = null;
        _mockRepository
            .Setup(r => r.SavePageSecretsAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => savedSecrets = json)
            .Returns(Task.CompletedTask);

        var fakeClient = new FakeStreamingLlmClient(
            "Il ", "était ", "une fois.\n", "=== NOTES CACHÉES ===\n", "- Le roi cache une seconde couronne.\n");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        var shown = new List<string>();
        await foreach (var chunk in service.GenerateNextPageStreamingAsync(slotName, "Continuer"))
            shown.Add(chunk);

        // Assert — the player saw the page only; the notes became the page's hidden secrets.
        string.Concat(shown).Should().Be("Il était une fois.\n");
        savedText.Should().Be("Il était une fois.");
        System.Text.Json.JsonSerializer.Deserialize<List<Narratum.Orchestration.Models.StorySecret>>(savedSecrets!)
            .Should().Equal(new Narratum.Orchestration.Models.StorySecret("Le roi cache une seconde couronne.", "plot", false));
        fakeClient.Requests.Should().NotContain(r => (AgentType)r.Metadata["llm.agentType"] == AgentType.Secret);
        fakeClient.Requests.First(r => (AgentType)r.Metadata["llm.agentType"] == AgentType.Narrator)
            .SystemPrompt.Should().Contain(NarratorNotes.Separator);
    }

    [Fact]
    public async Task PreviewNextPromptAsync_GivesTheNarratorsPrompt_AsTheGenerationSendsIt_WithoutCallingAModel()
    {
        // Arrange — P6 of the prompt audit: see what the narrator will read before writing the page.
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World");
        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 3, "Elle referme la porte.", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 4,
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 4, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        var fakeClient = new FakeStreamingLlmClient("Il ", "pleut.\n", "=== NOTES CACHÉES ===\n");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        var preview = await service.PreviewNextPromptAsync(slotName, "Ouvrir la fenêtre", authorDirective: "Le soir même, à 20 h.");

        // Assert — no model was called; then the generation sends that very prompt.
        fakeClient.Requests.Should().BeEmpty();
        preview.User.Should().Contain("CE QUE LE JOUEUR A CHOISI POUR CETTE PAGE :\n« Ouvrir la fenêtre »");
        preview.Warnings.Should().ContainSingle().Which.Should().Contain("« Le soir même »").And.Contain("choisir « Saut »");
        preview.Parameters.Should().Contain("tokens max");

        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, "Ouvrir la fenêtre", authorDirective: "Le soir même, à 20 h."))
        {
        }

        var sent = fakeClient.Requests.First(r => (AgentType)r.Metadata["llm.agentType"] == AgentType.Narrator);
        sent.SystemPrompt.Should().Be(preview.System);
        sent.UserPrompt.Should().Be(preview.User);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_ASeparatorWithoutNotes_MeansNothingPrepared_NotAJobForTheSecretsAgent()
    {
        // Arrange — P3: notes only when the page prepares something; the narrator wrote none.
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World");
        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1,
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        string? savedSecrets = null;
        _mockRepository
            .Setup(r => r.SavePageSecretsAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => savedSecrets = json)
            .Returns(Task.CompletedTask);

        var fakeClient = new FakeStreamingLlmClient("Il ", "était ", "une fois.\n", "=== NOTES CACHÉES ===\n");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, "Continuer"))
        {
        }

        // Assert
        savedSecrets.Should().Be("[]");
        fakeClient.Requests.Should().NotContain(r => (AgentType)r.Metadata["llm.agentType"] == AgentType.Secret);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_Consistency_CorrectsTheSentence_BeforeTheOtherAgentsReadThePage()
    {
        // Arrange — the consistency agent finds bare feet where the sheet says boots (lot 10; Q15).
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World");
        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1,
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        string? correctedText = null;
        _mockRepository
            .Setup(r => r.UpdatePageTextAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, text, _) => correctedText = text)
            .Returns(Task.CompletedTask);
        string? savedCorrections = null;
        _mockRepository
            .Setup(r => r.SavePageCorrectionsAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => savedCorrections = json)
            .Returns(Task.CompletedTask);

        const string report = """
            {"Issues":[{"Sentence":"Ilse avance pieds nus.","Contradicts":"Ilse porte des bottes (fiche)","Correction":"Ilse avance dans ses bottes."}]}
            """;
        var fakeClient = new FakeStreamingLlmClient("Ilse avance pieds nus. ", "La porte grince.")
        {
            Responder = r => (AgentType)r.Metadata["llm.agentType"] == AgentType.Consistency ? report : null,
        };
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, "Avancer"))
        {
        }

        // Assert — the page is corrected and the correction noted; every later agent reads it so.
        correctedText.Should().Be("Ilse avance dans ses bottes. La porte grince.");
        System.Text.Json.JsonSerializer.Deserialize<List<PageCorrection>>(savedCorrections!).Should().Equal(
            new PageCorrection("Ilse avance pieds nus.", "Ilse avance dans ses bottes.", "Ilse porte des bottes (fiche)"));
        fakeClient.Requests
            .Where(r => (AgentType)r.Metadata["llm.agentType"] is AgentType.Summary or AgentType.Character or AgentType.Choice)
            .Should().NotBeEmpty()
            .And.OnlyContain(r => r.UserPrompt.Contains("Ilse avance dans ses bottes.") && !r.UserPrompt.Contains("pieds nus"));
    }

    [Fact]
    public async Task UndoCorrectionAsync_PutsTheSentenceBack_AndKeepsTheCorrectionNoted()
    {
        var correction = new PageCorrection("Il ajuste ses lunettes.", "Il ajuste son monocle.", "monocle");
        _mockRepository
            .Setup(r => r.GetPageCorrectionsAsync("slot", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(System.Text.Json.JsonSerializer.Serialize(new[] { correction }));
        _mockRepository
            .Setup(r => r.LoadPageAsync("slot", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                "slot", 2, "Le Maître entre. Il ajuste son monocle.", "intent", "m", DateTime.UtcNow, StoryState.Create(Id.New(), "W"))));

        var undone = await _service.UndoCorrectionAsync("slot", 2, 0);

        undone!.Value.Text.Should().Be("Le Maître entre. Il ajuste ses lunettes.");
        undone.Value.Corrections.Should().Equal(correction with { Undone = true });
        _mockRepository.Verify(r => r.UpdatePageTextAsync("slot", 2, "Le Maître entre. Il ajuste ses lunettes.", It.IsAny<CancellationToken>()));
        (await _service.UndoCorrectionAsync("slot", 2, 5)).Should().BeNull();
    }

    [Fact]
    public async Task UpdatePageSecretsAsync_SavesTheAuthorsSecrets_Cleaned()
    {
        string? saved = null;
        _mockRepository
            .Setup(r => r.SavePageSecretsAsync("slot", 3, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => saved = json)
            .Returns(Task.CompletedTask);

        var result = await _service.UpdatePageSecretsAsync("slot", 3,
        [
            new Narratum.Orchestration.Models.StorySecret("  La porte mène au sommet.  ", "Location", true),
            new Narratum.Orchestration.Models.StorySecret(" ", "plot", false),
            new Narratum.Orchestration.Models.StorySecret("Le Maître ment.", "inconnue", false),
        ]);

        result.Should().Equal(
            new Narratum.Orchestration.Models.StorySecret("La porte mène au sommet.", "location", true),
            new Narratum.Orchestration.Models.StorySecret("Le Maître ment.", "plot", false));
        System.Text.Json.JsonSerializer.Deserialize<List<Narratum.Orchestration.Models.StorySecret>>(saved!).Should().Equal(result);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_WhenIntentTooLong_Throws()
    {
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini" }),
            new FakeStreamingLlmClient("x"),
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        var act = async () =>
        {
            await foreach (var _ in service.GenerateNextPageStreamingAsync("slot", new string('x', 1001)))
            {
            }
        };

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_RunsAllAgents_AndPersistsTheirTraces()
    {
        // Arrange — a story with a character so the Character agent also runs (4 agents total)
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World")
            .WithCharacters(new CharacterState(Id.New(), "Alice"));

        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        string? capturedExpertJson = null;
        _mockRepository
            .Setup(r => r.SavePageExpertDataAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => capturedExpertJson = json)
            .Returns(Task.CompletedTask);

        var fakeClient = new FakeStreamingLlmClient("Il ", "était ", "une fois.");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act — request an explicit model for this page
        var received = new List<string>();
        await foreach (var chunk in service.GenerateNextPageStreamingAsync(slotName, "Continue", "phi-4"))
            received.Add(chunk);

        // Assert — user sees only the streamed narrator prose
        string.Concat(received).Should().Be("Il était une fois.");

        // Every prompt sent to the model carries the French-only directive...
        fakeClient.Requests.Should().NotBeEmpty();
        fakeClient.Requests.Should().OnlyContain(r =>
            (r.SystemPrompt + r.UserPrompt).Contains("EXCLUSIVEMENT en français"));

        // ...and the chosen model actually reaches every request (llm.model metadata).
        fakeClient.Requests.Should().OnlyContain(r =>
            r.Metadata.ContainsKey("llm.model") && (string)r.Metadata["llm.model"] == "phi-4");

        // The page is saved as generated with that model.
        _mockRepository.Verify(r => r.SavePageAsync(slotName, 1, It.IsAny<string>(), It.IsAny<string>(),
            "phi-4", It.IsAny<StoryState>(), It.IsAny<CancellationToken>()), Times.Once);

        // Expert traces were persisted for all four agents
        capturedExpertJson.Should().NotBeNull();
        var traces = System.Text.Json.JsonSerializer.Deserialize<List<AgentTraceInfo>>(capturedExpertJson!);
        traces.Should().NotBeNull();
        traces!.Select(t => t.Agent).Should().Contain(new[] { "Résumé de page", "Narrateur", "Cohérence", "Contexte" });
        traces!.Should().Contain(t => t.Agent.StartsWith("Personnage"));
        traces!.Single(t => t.Agent == "Narrateur").Output.Should().Be("Il était une fois.");
        _mockRepository.Verify(r => r.SavePageExpertDataAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_WithAnAnalyst_SplitsTheAgentsBetweenTheTwoModels()
    {
        // Arrange — writer and analyst are two different models (step 2).
        const string writer = "lmstudio:cydonia-24b-v4.3";
        const string analyst = "lmstudio:huihui-qwen3.8-27b-abliterated";
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World")
            .WithCharacters(new CharacterState(Id.New(), "Alice"));

        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", writer, DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", writer, DateTime.UtcNow, state)));

        string? capturedExpertJson = null;
        _mockRepository
            .Setup(r => r.SavePageExpertDataAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => capturedExpertJson = json)
            .Returns(Task.CompletedTask);

        // The previous page's roster: its facts must reach the consistency agent (2.9) and survive
        // an agent that answers nothing usable (2.8 — the fake client never returns JSON).
        _mockRepository
            .Setup(r => r.GetPageCharactersAsync(slotName, 0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new Narratum.Orchestration.Models.CharacterProfile(
                    "Livia Sombreverre", "Protagoniste", "Souffleuse", "", ["Marche pieds nus dans la cendre"]),
            }));
        string? savedRoster = null;
        _mockRepository
            .Setup(r => r.SavePageCharactersAsync(slotName, 1, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => savedRoster = json)
            .Returns(Task.CompletedTask);

        // Twenty hidden secrets over the earlier pages.
        _mockRepository
            .Setup(r => r.GetAllPageSecretsAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Enumerable.Range(1, 20)
                .Select(i => System.Text.Json.JsonSerializer.Serialize(new[] { new Narratum.Orchestration.Models.StorySecret($"Secret {i:00}", "plot", false) }))
                .ToList());

        var fakeClient = new FakeStreamingLlmClient("Il ", "était ", "une fois.");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, "Souffler", writer, analystModel: analyst))
        {
        }

        // Assert — the narrator alone runs on the writer; every other agent on the analyst.
        static AgentType AgentOf(LlmRequest r) => (AgentType)r.Metadata["llm.agentType"];

        var narrator = fakeClient.Requests.Where(r => AgentOf(r) == AgentType.Narrator).ToList();
        narrator.Should().ContainSingle();
        narrator[0].Metadata["llm.model"].Should().Be(writer);

        // The player's choice closes the narrator's prompt, as an order (it was ignored when buried
        // at the top), after the story context.
        var prompt = narrator[0].UserPrompt;
        prompt.Should().Contain("CE QUE LE JOUEUR A CHOISI POUR CETTE PAGE :\n« Souffler »");
        prompt.IndexOf("CE QUE LE JOUEUR A CHOISI", StringComparison.Ordinal)
            .Should().BeGreaterThan(prompt.IndexOf("PAGES RÉCENTES", StringComparison.Ordinal));

        // The narrator's notes (P3): the 4 most recent, as ideas, after the story and before the choice.
        var ideas = prompt.IndexOf("TES IDÉES NOTÉES EN COURS DE ROUTE (des pistes possibles, jamais des faits établis", StringComparison.Ordinal);
        ideas.Should().BeGreaterThan(prompt.IndexOf("PAGES RÉCENTES", StringComparison.Ordinal))
            .And.BeLessThan(prompt.IndexOf("CE QUE LE JOUEUR A CHOISI", StringComparison.Ordinal));
        prompt.Should().Contain("- Secret 20").And.Contain("- Secret 17").And.NotContain("- Secret 16");
        prompt.Should().NotContain("FILS CACHÉS").And.NotContain("— en secret :");

        var analysis = fakeClient.Requests.Where(r => AgentOf(r) != AgentType.Narrator).ToList();
        analysis.Should().NotBeEmpty();
        analysis.Select(r => (string)r.Metadata["llm.model"]).Should().AllBe(analyst);

        // Every analysis call shares the system prompt (the structured fallback appends its schema after it)...
        analysis.Select(r => r.SystemPrompt.StartsWith(AnalystPrompts.System, StringComparison.Ordinal)).Should().AllBeEquivalentTo(true);

        // ...and the agents after the page open their message with the same context (design 2.E).
        var afterPage = fakeClient.Requests
            .Where(r => AgentOf(r) is AgentType.Consistency or AgentType.Character or AgentType.Choice or AgentType.Secret)
            .Select(r => r.UserPrompt)
            .ToList();
        afterPage.Should().HaveCountGreaterThanOrEqualTo(4);
        var sharedPrefix = afterPage[0][..afterPage[0].IndexOf("=== CONSIGNE", StringComparison.Ordinal)];
        sharedPrefix.Should().Contain("DERNIÈRE PAGE :\nIl était une fois.");
        afterPage.Should().OnlyContain(p => p.StartsWith(sharedPrefix, StringComparison.Ordinal));

        // The consistency agent checks against the characters' facts and the previous page.
        var consistency = fakeClient.Requests.First(r => AgentOf(r) == AgentType.Consistency).UserPrompt;
        consistency.Should().Contain("Livia Sombreverre : Marche pieds nus dans la cendre");
        consistency.Should().NotContain("FIN DE LA PAGE PRÉCÉDENTE", "page 0 is the run's technical sheet, not a page to continue (P2, C11)");

        // A character agent that returns nothing usable keeps the previous sheets.
        savedRoster.Should().Contain("Marche pieds nus dans la cendre");

        // Page 1: the sheets agent is asked for every value, and with no usable answer the sheet is
        // still full before the first choice — neutral scores, « non précisé » fields.
        fakeClient.Requests.Where(r => AgentOf(r) == AgentType.Character && r.UserPrompt.Contains("FICHES À COMPLÉTER", StringComparison.Ordinal))
            .Should().NotBeEmpty();
        var livia = System.Text.Json.JsonSerializer.Deserialize<List<Narratum.Orchestration.Models.CharacterProfile>>(savedRoster!)!.Single();
        livia.Appearance.Should().HaveCount(CharacterSheet.DefaultAppearanceFields.Count).And.OnlyContain(a => a.Value == CharacterRegister.Unspecified);
        livia.Personality.Should().HaveCount(CharacterSheet.DefaultPersonalityTraits.Count).And.OnlyContain(t => t.Value == CharacterRegister.NeutralScore);

        // Every call carries a token counter, for the Expert speed display.
        fakeClient.Requests.Should().OnlyContain(r => r.Metadata.ContainsKey(LlmUsage.MetadataKey));

        // The backstage says which model ran each agent.
        var traces = System.Text.Json.JsonSerializer.Deserialize<List<AgentTraceInfo>>(capturedExpertJson!)!;
        traces.Single(t => t.Agent == "Paramètres").Model.Should().Be(writer);
        traces.Where(t => t.Agent is "Résumé de page" or "Cohérence" or "Personnages" or GenerationTimeline.SheetsAgent or "Choix" or "Secrets")
            .Should().HaveCount(6).And.OnlyContain(t => t.Model == analyst);
    }

    [Theory]
    [InlineData(10_239, 2_536.0, 335, 43.5)]   // streamed narrator: the wait before the first token is left out
    [InlineData(90_627, null, 318, 3.5)]       // analysis agent: whole call
    public void TokensPerSecond_MeasuresTheWritingSpeed(double durationMs, double? firstTokenMs, int tokens, double expected)
    {
        var trace = new AgentTraceInfo("Agent", "rôle", "sortie", durationMs, "m", 800, tokens, firstTokenMs);

        trace.TokensPerSecond().Should().BeApproximately(expected, 0.1);
        (trace with { CompletionTokens = null }).TokensPerSecond().Should().BeNull();
    }

    [Fact]
    public async Task GetAgentTraceAsync_DeserializesStoredTraces()
    {
        var slotName = "test-slot";
        var stored = System.Text.Json.JsonSerializer.Serialize(new List<AgentTraceInfo>
        {
            new("Résumé", "Condense", "un résumé", 12.0),
            new("Narrateur", "Prose", "le texte", 340.0),
        });

        _mockRepository
            .Setup(r => r.GetPageExpertDataAsync(slotName, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);

        var traces = await _service.GetAgentTraceAsync(slotName, 1);

        traces.Should().HaveCount(2);
        traces[0].Agent.Should().Be("Résumé");
        traces[1].Output.Should().Be("le texte");
    }

    [Fact]
    public async Task GetAgentTraceAsync_WhenNoData_ReturnsEmpty()
    {
        _mockRepository
            .Setup(r => r.GetPageExpertDataAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var traces = await _service.GetAgentTraceAsync("slot", 0);

        traces.Should().BeEmpty();
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_WhenPostAgentsFail_StillSavesThePage()
    {
        // Arrange — the non-streaming agent calls all throw (e.g. a timeout / exhausted retries)
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World")
            .WithCharacters(new CharacterState(Id.New(), "Alice"));

        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 0, "Previous page", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 1, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 1, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini" }),
            new ThrowingAgentsStreamingClient("Il ", "était ", "une fois."),
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        // Act
        var received = new List<string>();
        await foreach (var chunk in service.GenerateNextPageStreamingAsync(slotName, "Continue"))
            received.Add(chunk);

        // Assert — the streamed narrative reached the user AND was persisted, despite the
        // Summary/Consistency/Character agents all failing.
        string.Concat(received).Should().Be("Il était une fois.");
        _mockRepository.Verify(r => r.SavePageAsync(slotName, 1, "Il était une fois.",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Streams the narrator fine, but every non-streaming agent call throws.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateNextPageStreamingAsync_NarratorPrompt_NeverSaysTheStoryHasJustBegun_AndAnchorsContinuingAlone(bool alone)
    {
        // Seen live on 29/11/2026: at page 23, asked to go on alone, the narrator wrote the opening
        // scene again — its prompt opened on « 0 événements » and « L'histoire commence à peine ».
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World").WithCharacters(new CharacterState(Id.New(), "Livia"));
        const string previousPage = "Livia plonge vers le fond du lac. L'entité s'élève, libérée. Elle comprend enfin.";

        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 22, previousPage, "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 23, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 23, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        var fakeClient = new FakeStreamingLlmClient("La suite.");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        var intent = alone ? GenerationService.AutoContinueIntent : "Fuir vers le pont";
        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, intent))
        {
        }

        var narrator = fakeClient.Requests.First(r => Equals(r.Metadata["llm.agentType"], AgentType.Narrator)).UserPrompt;
        narrator.Should().NotContainAny("commence à peine", "événements", "faits connus", "PERSONNAGES PRÉSENTS");
        if (alone)
        {
            narrator.Should().Contain("AUCUN CHOIX DU JOUEUR")
                .And.Contain("là où s'arrête la page 22")
                .And.Contain("« Livia plonge vers le fond du lac. L'entité s'élève, libérée. Elle comprend enfin. »")
                .And.NotContain("CE QUE LE JOUEUR A CHOISI");
        }
        else
        {
            narrator.Should().Contain("CE QUE LE JOUEUR A CHOISI POUR CETTE PAGE :\n« Fuir vers le pont »")
                .And.NotContain("AUCUN CHOIX DU JOUEUR");
        }
    }

    [Theory]
    [InlineData("Un orage éclate pendant la scène.")]
    [InlineData(null)]
    public async Task GenerateNextPageStreamingAsync_HiddenDirective_ReachesTheNarratorAfterTheAction_AndStaysWithThePage(string? directive)
    {
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World").WithCharacters(new CharacterState(Id.New(), "Livia"));
        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 3, "Livia attend sur le pont.", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 4, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 4, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));

        var fakeClient = new FakeStreamingLlmClient("La suite.");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, "Traverser le pont", authorDirective: directive))
        {
        }

        var narrator = fakeClient.Requests.First(r => Equals(r.Metadata["llm.agentType"], AgentType.Narrator)).UserPrompt;
        if (directive is null)
        {
            narrator.Should().NotContain("ÉVÉNEMENT À FAIRE ARRIVER", "an ordinary page keeps the same prompt");
            _mockRepository.Verify(r => r.SavePageDirectiveAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            return;
        }

        var action = narrator.IndexOf("« Traverser le pont »", StringComparison.Ordinal);
        // A directive without a kind is an event (étape 2): its own wording, after the action.
            var hidden = narrator.IndexOf("ÉVÉNEMENT À FAIRE ARRIVER DANS CETTE PAGE", StringComparison.Ordinal);
        action.Should().BeGreaterThan(0);
        hidden.Should().BeGreaterThan(action, "the directive follows the player's action, at the end of the prompt");
        narrator.Should().Contain("« Un orage éclate pendant la scène. »");
        _mockRepository.Verify(r => r.SavePageDirectiveAsync(slotName, 4, directive, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GenerateNextPageStreamingAsync_GivesTheSceneToTheNarrator_AndKeepsTheNewOneWithThePage()
    {
        var slotName = "test-slot";
        var state = StoryState.Create(Id.New(), "Test World");
        _mockRepository
            .Setup(r => r.LoadLatestPageAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 5, "Ilse monte vers la tour.", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.SavePageAsync(slotName, 6, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<StoryState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Narratum.Core.PageSnapshot>.Ok(new Narratum.Core.PageSnapshot(
                slotName, 6, "saved", "intent", "phi-4-mini", DateTime.UtcNow, state)));
        _mockRepository
            .Setup(r => r.GetPageSceneAsync(slotName, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync("""{"ElapsedMinutes":720,"Place":"La Tour","Present":["Ilse Varn"]}""");
        _mockRepository
            .Setup(r => r.GetPageCharactersAsync(slotName, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync("""[{"Name":"Ilse Varn","Role":"","Description":"","Evolution":"","KeyFacts":[],"FromUniverse":true,"Met":true,"Appearance":{"accessoires":"gants de laine"},"Secret":"Elle dessine en dormant."}]""");
        string? savedScene = null;
        _mockRepository
            .Setup(r => r.SavePageSceneAsync(slotName, 6, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, int, string, CancellationToken>((_, _, json, _) => savedScene = json)
            .Returns(Task.CompletedTask);

        var fakeClient = new FakeStreamingLlmClient("Ilse pousse la porte de la tour.");
        var service = new GenerationService(
            new FullOrchestrationService(new Mock<ILlmClient>().Object),
            _mockRepository.Object,
            new ModelSelectionService(new LlmClientConfig { DefaultModel = "phi-4-mini", NarratorModel = "phi-4-mini" }),
            fakeClient,
            new Mock<IImageGenerator>().Object,
            CreateImageStorage(),
            new Mock<IUniverseRepository>().Object,
            NullLogger<GenerationService>.Instance);

        await foreach (var _ in service.GenerateNextPageStreamingAsync(slotName, "Entrer"))
        {
        }

        var narrator = fakeClient.Requests.First(r => Equals(r.Metadata["llm.agentType"], AgentType.Narrator)).UserPrompt;
        narrator.Should().Contain("ÉTAT DE LA SCÈNE À LA FIN DE LA PAGE PRÉCÉDENTE : moment : Jour 1, soir · lieu : La Tour · présents : Ilse Varn.");
        narrator.IndexOf("ÉTAT DE LA SCÈNE", StringComparison.Ordinal).Should()
            .BeLessThan(narrator.IndexOf("CE QUE LE JOUEUR A CHOISI", StringComparison.Ordinal), "the scene comes just before the player's action");

        // Lot 5: the narrator knows what the characters in the scene wear, and their secret; the
        // consistency agent knows what they wore.
        var characters = narrator.IndexOf("PERSONNAGES EN SCÈNE", StringComparison.Ordinal);
        characters.Should().BeGreaterThan(narrator.IndexOf("ÉTAT DE LA SCÈNE", StringComparison.Ordinal))
            .And.BeLessThan(narrator.IndexOf("CE QUE LE JOUEUR A CHOISI", StringComparison.Ordinal));
        narrator.Should().Contain("- Ilse Varn : porte accessoires = gants de laine")
            .And.Contain("jamais d'aveu, jamais le nom) : Elle dessine en dormant.");
        fakeClient.Requests.First(r => r.UserPrompt.Contains("=== CONSIGNE : COHÉRENCE")).UserPrompt
            .Should().Contain("Au début de la page, Ilse Varn porte : accessoires = gants de laine");

        // The fake agent gives no usable report: the clock stays, Ilse (named in the page) is present.
        savedScene.Should().NotBeNull();
        var scene = System.Text.Json.JsonSerializer.Deserialize<SceneState>(savedScene!)!;
        scene.ElapsedMinutes.Should().Be(720);
        scene.Place.Should().Be("La Tour");
        scene.Present.Should().Equal("Ilse Varn");
    }

    private sealed class ThrowingAgentsStreamingClient(params string[] chunks) : ILlmClient, IStreamingLlmClient
    {
        public string ClientName => "Throwing";

        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<Result<LlmResponse>> GenerateAsync(LlmRequest request, CancellationToken cancellationToken = default)
            => throw new TimeoutException("simulated agent timeout");

        public async IAsyncEnumerable<string> GenerateStreamingAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var chunk in chunks)
            {
                await Task.Yield();
                yield return chunk;
            }
        }
    }

    /// <summary>Fake client that streams a fixed set of fragments and records the requests it receives.</summary>
    private sealed class FakeStreamingLlmClient(params string[] chunks) : ILlmClient, IStreamingLlmClient
    {
        public List<LlmRequest> Requests { get; } = new();

        /// <summary>An agent's answer for a given request; null falls back to the chunks.</summary>
        public Func<LlmRequest, string?>? Responder { get; init; }

        public string ClientName => "Fake";

        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<Result<LlmResponse>> GenerateAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Result<LlmResponse>.Ok(new LlmResponse(request.RequestId, Responder?.Invoke(request) ?? string.Concat(chunks))));
        }

        public async IAsyncEnumerable<string> GenerateStreamingAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            foreach (var chunk in chunks)
            {
                await Task.Yield();
                yield return chunk;
            }
        }
    }

    [Fact]
    public async Task GetDisplayNameAsync_ReturnsDisplayName()
    {
        // Arrange
        var slotName = "test-slot";
        var expectedName = "My Epic Story";

        _mockRepository
            .Setup(r => r.GetDisplayNameAsync(slotName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedName);

        // Act
        var result = await _service.GetDisplayNameAsync(slotName);

        // Assert
        result.Should().Be(expectedName);
    }
}
