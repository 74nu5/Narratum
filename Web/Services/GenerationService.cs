using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Narratum.Core;
using Narratum.State;
using Narratum.Orchestration.Services;
using Narratum.Orchestration.Models;
using Narratum.Orchestration.Llm;
using Narratum.Orchestration.Prompts;
using Narratum.Orchestration.Stages;
using Narratum.Orchestration.Configuration;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// Service for Blazor UI to interact with narrative generation.
/// Wraps FullOrchestrationService and IStoryRepository (hexagonal architecture).
/// </summary>
public class GenerationService : IGenerationService
{
    private readonly FullOrchestrationService _orchestrator;
    private readonly IStoryRepository _storyRepository;
    private readonly ModelSelectionService _modelSelector;
    private readonly ILlmClient _llmClient;
    private readonly IImageGenerator _imageGenerator;
    private readonly ImageStorageService _imageStorage;
    private readonly IUniverseRepository _universes;
    private readonly ILogger<GenerationService> _logger;

    // Model profiles (decision D2). Optional so the service still runs on agent defaults alone.
    private readonly ModelProfileService? _profiles;

    // The story's memory and the context budget (step 3). Optional: without them, the narrator gets
    // the last page alone, as tests and stories without memory expect.
    private readonly StoryMemoryService? _memory;
    private readonly LmStudioState? _lmStudio;
    private readonly TokenEstimator _estimator;

    /// <summary>Context assumed for a model whose loaded context is unknown (not LM Studio).</summary>
    private const int DefaultLocalContext = 8192;

    /// <summary>Context of a cloud deployment: far beyond what a page needs.</summary>
    private const int CloudContext = 128_000;
    private readonly PromptOptimizationService _promptOptimizer = new();
    private readonly AgentTemperatureConfig _temperatures = AgentTemperatureConfig.Default;

    /// <summary>
    /// Forces French output; appended to every prompt sent to the model. A safety net now that
    /// every prompt is written in French.
    /// </summary>
    private const string FrenchOnly = AnalystPrompts.FrenchOnly;

    /// <summary>The most secrets a page keeps, as its prompt asks.</summary>
    private const int MaxSecretsPerPage = 3;

    /// <summary>The intent of « Continuer seul »: the story goes on with no choice from the player.</summary>
    public const string AutoContinueIntent = "Poursuis naturellement le récit, sans changer de direction.";

    /// <summary>How much of the previous page's end anchors a page written with no choice.</summary>
    internal const int ContinueAnchorChars = 300;

    /// <summary>Hidden secrets the narrator is reminded of: the most recent ones.</summary>
    internal const int MaxHiddenSecrets = 15;

    public GenerationService(
        FullOrchestrationService orchestrator,
        IStoryRepository storyRepository,
        ModelSelectionService modelSelector,
        ILlmClient llmClient,
        IImageGenerator imageGenerator,
        ImageStorageService imageStorage,
        IUniverseRepository universes,
        ILogger<GenerationService> logger,
        ModelProfileService? profiles = null,
        StoryMemoryService? memory = null,
        LmStudioState? lmStudio = null,
        TokenEstimator? estimator = null)
    {
        _profiles = profiles;
        _memory = memory;
        _lmStudio = lmStudio;
        _estimator = estimator ?? new TokenEstimator();
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _storyRepository = storyRepository ?? throw new ArgumentNullException(nameof(storyRepository));
        _modelSelector = modelSelector ?? throw new ArgumentNullException(nameof(modelSelector));
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _imageGenerator = imageGenerator ?? throw new ArgumentNullException(nameof(imageGenerator));
        _imageStorage = imageStorage ?? throw new ArgumentNullException(nameof(imageStorage));
        _universes = universes ?? throw new ArgumentNullException(nameof(universes));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Creates a new story slot in the database with initial state (page 0).
    /// </summary>
    public async Task<Result<string>> CreateStoryAsync(
        string slotName,
        StoryCreationRequest request,
        CancellationToken ct = default)
    {
        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["SlotName"] = slotName,
            ["OperationId"] = Guid.NewGuid()
        });

        _logger.LogInformation("Starting story creation for slot {SlotName}", slotName);

        // Validate inputs
        if (string.IsNullOrWhiteSpace(slotName))
        {
            _logger.LogWarning("Story creation failed: empty slot name");
            return Result<string>.Fail("Le nom du slot ne peut pas être vide");
        }

        if (request == null)
        {
            _logger.LogWarning("Story creation failed: null request");
            return Result<string>.Fail("La requête ne peut pas être nulle");
        }

        if (string.IsNullOrWhiteSpace(request.WorldName))
        {
            _logger.LogWarning("Story creation failed: empty world name");
            return Result<string>.Fail("Le nom du monde ne peut pas être vide");
        }

        // No minimum cast (decision Q2): a universe may have no character, the story invents them.

        // Create initial state with characters
        var worldId = Id.New();
        var characterStates = request.Characters.Select(c =>
        {
            var id = Id.New();
            return new CharacterState(id, c.Name);
        }).ToArray();

        var storyState = StoryState.Create(worldId, request.WorldName)
            .WithCharacters(characterStates);

        var initText = $"Histoire créée: {request.WorldName}\nGenre: {request.GenreStyle}" +
            (string.IsNullOrWhiteSpace(request.WorldDescription) ? "" : $"\nMonde: {request.WorldDescription}") +
            $"\nPersonnages: {string.Join(", ", request.Characters.Select(c => c.Name))}";

        var displayDescription = string.IsNullOrWhiteSpace(request.NarrativeStyle)
            ? request.GenreStyle
            : $"{request.GenreStyle} — {request.NarrativeStyle}";

        // Use repository (hexagonal architecture). The chosen model is stored on page 0
        // so the generation view can default to it.
        var result = await _storyRepository.CreateStoryAsync(
            slotName,
            request.WorldName,
            request.GenreStyle,
            displayDescription,
            storyState,
            initText,
            _modelSelector.NormalizeOrDefault(request.Model),
            ct);

        // Persist the full world definition: characters' descriptions, locations and narrative
        // style used to be collected by the wizard and then dropped on the floor. They now
        // survive as the story's bible and are fed back into every page (see the narrator below).
        if (result is Result<StoryMetadata>.Success)
        {
            var world = new StoryWorld(
                request.WorldName,
                request.GenreStyle,
                request.WorldDescription,
                request.NarrativeStyle,
                request.Sheets,
                [.. (request.Locations ?? []).Select(l => new WorldPlace(l.Name, l.Description))],
                request.Prologue,
                request.Objective,
                request.NarratorRules,
                request.AppearanceFields,
                request.PersonalityTraits,
                request.Scene,
                request.NarrationPerson,
                request.PlayedCharacter);

            try
            {
                await _storyRepository.SaveStoryWorldAsync(slotName, JsonSerializer.Serialize(world), ct);
                await SeedRunAsync(slotName, world, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to persist the world bible for {SlotName}", slotName);
            }
        }

        return result.Match<Result<string>>(
            onSuccess: metadata =>
            {
                _logger.LogInformation(
                    "Story created successfully. SlotName: {SlotName}, WorldName: {WorldName}, Characters: {CharacterCount}",
                    metadata.SlotName, request.WorldName, request.Characters.Count());
                return Result<string>.Ok(metadata.SlotName);
            },
            onFailure: error =>
            {
                _logger.LogError("Story creation failed: {Error}", error);
                return Result<string>.Fail(error);
            });
    }

    /// <summary>
    /// Generates next page using FullOrchestrationService.
    /// </summary>
    public async Task<Result<PageInfo>> GenerateNextPageAsync(
        string slotName,
        string intentDescription,
        CancellationToken ct = default)
    {
        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["SlotName"] = slotName,
            ["OperationId"] = Guid.NewGuid()
        });

        _logger.LogInformation("Starting page generation for slot {SlotName}", slotName);

        // Validate inputs
        if (string.IsNullOrWhiteSpace(slotName))
        {
            _logger.LogWarning("Page generation failed: empty slot name");
            return Result<PageInfo>.Fail("Le nom du slot ne peut pas être vide");
        }

        if (string.IsNullOrWhiteSpace(intentDescription))
        {
            _logger.LogWarning("Page generation failed: empty intent description");
            return Result<PageInfo>.Fail("La description de l'intention ne peut pas être vide");
        }

        if (intentDescription.Length > 1000)
        {
            _logger.LogWarning("Page generation failed: intent too long ({Length} chars)", intentDescription.Length);
            return Result<PageInfo>.Fail("La description de l'intention est trop longue (max 1000 caractères)");
        }

        // Load latest page using repository
        var loadResult = await _storyRepository.LoadLatestPageAsync(slotName, ct);

        if (loadResult is Result<Core.PageSnapshot>.Failure loadFailure)
        {
            _logger.LogError("Failed to load latest page for slot {SlotName}: {Error}", slotName, loadFailure.Message);
            return Result<PageInfo>.Fail(loadFailure.Message);
        }

        var latestPage = ((Result<Core.PageSnapshot>.Success)loadResult).Value;
        var storyState = latestPage.State;

        _logger.LogDebug("Loaded page {PageIndex} for slot {SlotName}", latestPage.PageIndex, slotName);

        // Create intent
        var intent = NarrativeIntent.Continue(intentDescription);

        // Execute pipeline
        var startTime = DateTime.UtcNow;
        var result = await _orchestrator.ExecuteCycleAsync(storyState, intent, ct);

        return await result.MatchAsync<Result<PageInfo>>(
            onSuccess: async pipelineResult =>
            {
                if (!pipelineResult.IsSuccess || pipelineResult.Output == null)
                {
                    _logger.LogError("Pipeline execution failed: {ErrorMessage}", pipelineResult.ErrorMessage);
                    return Result<PageInfo>.Fail(pipelineResult.ErrorMessage ?? "Génération échouée");
                }

                var generationTime = (DateTime.UtcNow - startTime).TotalSeconds;

                // Save new page using repository
                var saveResult = await _storyRepository.SavePageAsync(
                    slotName,
                    latestPage.PageIndex + 1,
                    pipelineResult.Output.NarrativeText,
                    intentDescription,
                    _modelSelector.CurrentNarratorModel,
                    storyState,
                    ct);

                return saveResult.Match<Result<PageInfo>>(
                    onSuccess: savedPage =>
                    {
                        _logger.LogInformation(
                            "Page generated successfully. SlotName: {SlotName}, PageIndex: {PageIndex}, GenerationTime: {GenerationTime:F2}s, Model: {Model}",
                            slotName, savedPage.PageIndex, generationTime, _modelSelector.CurrentNarratorModel);
                        return Result<PageInfo>.Ok(new PageInfo(
                            savedPage.PageIndex,
                            savedPage.NarrativeText,
                            savedPage.GeneratedAt));
                    },
                    onFailure: error =>
                    {
                        _logger.LogError("Failed to save generated page: {Error}", error);
                        return Result<PageInfo>.Fail(error);
                    });
            },
            onFailure: error =>
            {
                _logger.LogError("Pipeline execution failed: {Error}", error);
                return Task.FromResult(Result<PageInfo>.Fail(error));
            });
    }

    /// <summary>
    /// Streams the next page's narrative fragment-by-fragment, then persists it.
    /// This path calls the Narrator LLM directly (bypassing the batch orchestration
    /// pipeline) so text can be surfaced live; the completed page is saved at the end.
    /// </summary>
    public async IAsyncEnumerable<string> GenerateNextPageStreamingAsync(
        string slotName,
        string intentDescription,
        string? model = null,
        string? imageModel = null,
        SamplingOverride? samplingOverride = null,
        Action<GenerationNotice>? onNotice = null,
        string? analystModel = null,
        Action<GenerationProgress>? onProgress = null,
        string? authorDirective = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        void Started(string step) => onProgress?.Invoke(new GenerationProgress(step));
        void Ended(string step, AgentTraceInfo result) => onProgress?.Invoke(new GenerationProgress(step, result));

        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["SlotName"] = slotName,
            ["OperationId"] = Guid.NewGuid()
        });

        // Validate inputs (thrown errors are surfaced to the component's try/catch)
        if (string.IsNullOrWhiteSpace(slotName))
            throw new ArgumentException("Le nom du slot ne peut pas être vide", nameof(slotName));
        if (string.IsNullOrWhiteSpace(intentDescription))
            throw new ArgumentException("La description de l'intention ne peut pas être vide", nameof(intentDescription));
        if (intentDescription.Length > 1000)
            throw new ArgumentException("La description de l'intention est trop longue (max 1000 caractères)", nameof(intentDescription));

        if (_llmClient is not IStreamingLlmClient streamingClient)
            throw new InvalidOperationException("Le client LLM ne supporte pas le streaming");

        // Two models share the seven agents (step 2): the writer streams the prose, the analyst
        // runs every other agent. Without an analyst, the writer does both, as before.
        var chosenModel = _modelSelector.NormalizeOrDefault(model);
        var analyst = ResolveAnalyst(analystModel, chosenModel);
        _logger.LogInformation(
            "Starting multi-agent streaming generation for slot {SlotName} with writer {Model} and analyst {Analyst}",
            slotName, chosenModel, analyst);

        // Load the latest page to continue from
        var loadResult = await _storyRepository.LoadLatestPageAsync(slotName, ct);
        if (loadResult is Result<Core.PageSnapshot>.Failure loadFailure)
        {
            _logger.LogError("Failed to load latest page for slot {SlotName}: {Error}", slotName, loadFailure.Message);
            throw new InvalidOperationException(loadFailure.Message);
        }

        var latestPage = ((Result<Core.PageSnapshot>.Success)loadResult).Value;
        var storyState = latestPage.State;
        var intent = NarrativeIntent.Continue(intentDescription);

        // Agent traces are captured for Expert mode; the user only ever sees the Narrator's prose.
        var traces = new List<AgentTraceInfo>();

        // The world bible: what the author defined at creation (monde, ton, personnages, lieux).
        // Without it the narrator only ever sees names, and the setting stops constraining anything.
        var world = await GetStoryWorldAsync(slotName, ct);

        // The run's character register and scene (lots 3 and 7), as the previous page left them. A
        // run started before them has no register on page 0: the universe's sheets complete it.
        var sceneSettings = world?.Scene ?? SceneSettings.Default;
        var previousRoster = await GetPageCharactersAsync(slotName, latestPage.PageIndex, ct);
        var register = CharacterRegister.Reconcile(previousRoster, world?.Characters);
        var sceneBefore = await GetPageSceneAsync(slotName, latestPage.PageIndex, ct)
            ?? (latestPage.PageIndex == 0 ? SceneState.Start(sceneSettings) : new SceneState());
        var sceneLine = CharacterRegister.DescribeScene(sceneSettings, sceneBefore);

        // 1. The story's memory (step 3): no agent rereads the whole story any more. A story begun
        // before step 3, or a page whose summary failed, catches up here — usually nothing to do.
        Started(GenerationTimeline.Memory);
        var memoryTimer = Stopwatch.StartNew();
        var catchUp = _memory is null
            ? []
            : await _memory.CatchUpAsync(slotName, world, latestPage.PageIndex, AnalystRunner(analyst), ct);
        traces.AddRange(catchUp);

        var memory = _memory is null
            ? StoryMemoryView.LatestOnly(latestPage.PageIndex, latestPage.NarrativeText)
            : await _memory.LoadAsync(slotName, ct);
        var summaryText = memory.SummaryTextBefore(latestPage.PageIndex + 1);

        // Hidden secrets planted in earlier pages, fed back so the narrator can make them
        // subtly present without revealing them — the real hidden-state continuity that
        // story-maker generated but never re-consumed. With a memory, those of the closed chapters
        // come here (they change only when a chapter closes); the open chapter's ride on their
        // page's line, so the prompt stays one that only grows.
        var hiddenSecrets = _memory is null
            ? await GetHiddenSecretsAsync(slotName, ct)
            : ClosedChapterSecrets(memory, latestPage.PageIndex + 1);
        if (hiddenSecrets.Count > 0)
            _logger.LogInformation("Feeding {Count} hidden secret(s) into the narrator for continuity", hiddenSecrets.Count);
        var hiddenSecretsSection = hiddenSecrets.Count > 0
            ? "FILS CACHÉS À FAIRE VIVRE (contexte secret : fais-les affleurer subtilement, ne les révèle PAS explicitement) :\n"
                + string.Join("\n", hiddenSecrets.Select(s => $"- {s}"))
            : null;

        var worldSection = world is null
            ? string.Empty
            : "\n\nBIBLE DE L'UNIVERS (référence permanente — respecte-la, ne la recopie pas) :\n"
                + world.ToPromptSection();

        // 2. Narrator agent — the user-visible prose, streamed live, on the writer. Its story context
        // is assembled under the budget of the model's loaded context (design 3.C).
        // The narrator writes its own hidden notes after the page (lot 9; decision Q14): stable, so
        // in the system prompt, never in the part that changes from page to page.
        var narratorSystem = "Tu es un maître conteur qui écrit une narration immersive et vivante. "
            + NarratorNotes.Instruction + " " + FrenchOnly;
        var narratorParameters = await ParametersAsync(AgentType.Narrator, chosenModel, samplingOverride, ct);
        // The prompt runs from what changes least to what changes most: header and bible (never),
        // global summary (once a chapter), hidden secrets and the open chapter's summaries (one line
        // more per page), then the latest page and the player's choice. LM Studio rereads only what
        // follows the first difference with the previous page's prompt (measured on 29/11/2026: the
        // rest comes back from its cache even in an emptied slot), so that is all it rereads.
        // The story state's event history is never filled here: its lines would tell the narrator,
        // first thing, that the story has just begun. Seen live on 29/11/2026: asked to go on alone
        // at page 23, it wrote the opening scene again.
        var narratorHeader = _promptOptimizer.BuildOptimizedNarratorPrompt(storyState, intent, includeIntent: false, includeState: false) + worldSection;
        // The characters in the scene and their state (lot 5), right after the scene: the last thing
        // the narrator reads before the player's action, and the part that changes from page to page.
        var played = world?.PlayedCharacter;
        var sceneCharacters = CharacterRegister.ForNarrator(register, sceneBefore, $"{intentDescription} {authorDirective}", played);
        var narratorTail = SceneSection(sceneLine)
            + SceneCharactersSection(CharacterRegister.DescribeForNarrator(sceneCharacters))
            + NarratorTail(intentDescription, latestPage.PageIndex, latestPage.NarrativeText)
            + AuthorDirectiveSection(authorDirective) + "\n\n" + FrenchOnly
            // Seen live on 29/11/2026: given in the system prompt only, Cydonia never wrote its notes.
            + "\n\n" + NarratorNotes.Reminder;
        var budget = StoryContextAssembler.Budget(ContextLength(chosenModel), narratorParameters.MaxTokens);
        var assembled = StoryContextAssembler.Assemble(
            memory,
            budget,
            _estimator.Estimate(chosenModel, narratorSystem + narratorHeader + narratorTail),
            text => _estimator.Estimate(chosenModel, text),
            _memory is null ? StoryContextAssembler.MaxFullPages : await _memory.GetFullPagesAsync(ct),
            afterGlobal: hiddenSecretsSection,
            withSecrets: _memory is not null);
        var narratorPrompt = narratorHeader + "\n\n" + assembled.Section + narratorTail;

        // Expert mode: what the narrator was given (decision D9) and the context gauge.
        traces.Add(new AgentTraceInfo(
            "Mémoire", "Résumés transmis au narrateur",
            assembled.SummaryText ?? "(histoire encore courte : pages intégrales seulement)", 0));
        traces.Add(new AgentTraceInfo("Contexte", "Budget du narrateur", assembled.Describe(), 0, chosenModel));
        memoryTimer.Stop();
        Ended(GenerationTimeline.Memory, new AgentTraceInfo(
            "Mémoire", "Préparation de la mémoire", assembled.Describe(), memoryTimer.Elapsed.TotalMilliseconds, analyst,
            Sum(catchUp, t => t.PromptTokens), Sum(catchUp, t => t.CompletionTokens)));

        var narratorUsage = new LlmUsage();
        var narratorRequest = new LlmRequest(
            narratorSystem,
            narratorPrompt,
            narratorParameters,
            new Dictionary<string, object>
            {
                ["llm.agentType"] = AgentType.Narrator,
                ["llm.model"] = chosenModel,
                [LlmUsage.MetadataKey] = narratorUsage,
            });

        // The loop guard cuts the stream as soon as the narrator repeats itself (decision D3):
        // leaving the loop to run to the token cap would also feed it to every agent below.
        Started(GenerationTimeline.Narrator);
        var narratorTimer = Stopwatch.StartNew();
        var loopGuard = new RepetitionLoopDetector();
        var splitter = new NotesSplitter();
        double? firstTokenMs = null;
        await foreach (var chunk in streamingClient.GenerateStreamingAsync(narratorRequest, ct).WithCancellation(ct))
        {
            firstTokenMs ??= narratorTimer.Elapsed.TotalMilliseconds;

            // The page streams to the player up to the separator; the notes after it stay hidden.
            var shown = splitter.Append(chunk);
            if (shown.Length > 0)
            {
                yield return shown;
                if (loopGuard.Append(shown))
                    break;
            }

            if (splitter.NotesFull)
                break;
        }
        if (!splitter.Found && splitter.Flush() is { Length: > 0 } rest)
        {
            yield return rest;
            loopGuard.Append(rest);
        }
        narratorTimer.Stop();

        var pageText = loopGuard.LoopDetected ? loopGuard.KeptText() : splitter.Page;
        var notesText = splitter.Notes;
        if (!splitter.Found && !loopGuard.LoopDetected && NarratorNotes.SplitInline(pageText) is { } inline)
            (pageText, notesText) = inline; // the separator was written inside a line: the stream showed it
        var narratorNotes = NarratorNotes.Parse(notesText);
        var fullText = NarrativeCleanup.StripLeadingHeadings(pageText).TrimEnd();

        // The narrator ran into its token limit: never keep a page cut in mid-sentence. Seen live on
        // 29/11/2026 (« … Les bâtiments se »). Not when it reached its notes: the page was whole.
        var lengthCut = !loopGuard.LoopDetected
            && !splitter.Found
            && narratorUsage.HasData
            && narratorUsage.CompletionTokens >= narratorParameters.MaxTokens
            && NarrativeCleanup.TrimToLastSentence(fullText) is { } trimmed
            && trimmed.Length < fullText.Length;
        if (lengthCut)
            fullText = NarrativeCleanup.TrimToLastSentence(fullText)!;
        if (string.IsNullOrWhiteSpace(fullText))
            throw new InvalidOperationException("La génération n'a produit aucun texte");

        traces.Add(new AgentTraceInfo(
            "Narrateur", "Écrit la prose (texte affiché)", fullText, narratorTimer.Elapsed.TotalMilliseconds, chosenModel,
            Tokens(narratorUsage).Prompt, Tokens(narratorUsage).Completion, firstTokenMs));
        Ended(GenerationTimeline.Narrator, traces[^1]);
        Observe(narratorRequest, narratorUsage);
        if (narratorUsage.HasData)
        {
            _logger.LogInformation(
                "Narrator prompt: {Estimated} tokens estimated, {Actual} counted, budget {Budget}",
                assembled.EstimatedTokens, narratorUsage.PromptTokens, budget);
            if (narratorUsage.PromptTokens > budget)
                _logger.LogWarning("Narrator prompt over budget: {Actual} > {Budget} tokens", narratorUsage.PromptTokens, budget);
        }
        traces.Add(new AgentTraceInfo("Paramètres", "Envoyés au narrateur", ModelProfileService.Describe(narratorParameters), 0, chosenModel));

        if (lengthCut)
        {
            _logger.LogWarning("Narrator hit its token limit for slot {SlotName}; page trimmed to its last sentence", slotName);
            onNotice?.Invoke(new GenerationNotice(
                GenerationNoticeKind.LengthCut,
                "La page a atteint sa longueur maximale : elle a été coupée à sa dernière phrase complète.",
                fullText));
        }

        if (loopGuard.LoopDetected)
        {
            _logger.LogWarning("Narrator loop detected for slot {SlotName}; stream cut at character {Position}", slotName, loopGuard.LoopStart);
            traces.Add(new AgentTraceInfo(
                "Anti-boucle", "Coupe le flux quand le narrateur se répète",
                "Boucle détectée : le flux a été coupé et le texte ramené à sa dernière phrase complète.", 0));
            onNotice?.Invoke(new GenerationNotice(
                GenerationNoticeKind.LoopCut,
                "Le narrateur s'est mis à se répéter : le texte a été coupé à sa dernière phrase complète.",
                fullText));
        }

        // Save the page NOW. The narrative is the only user-visible output, and the user
        // just watched it stream in — the post-generation agents below must never cost them
        // that page (a slow/failing agent used to abort before the save ran).
        var newPageIndex = latestPage.PageIndex + 1;
        Started(GenerationTimeline.Save);
        var saveTimer = Stopwatch.StartNew();
        var saveResult = await _storyRepository.SavePageAsync(
            slotName, newPageIndex, fullText, intentDescription, chosenModel, storyState, ct);

        if (saveResult is Result<Core.PageSnapshot>.Failure saveFailure)
        {
            _logger.LogError("Failed to save streamed page: {Error}", saveFailure.Message);
            throw new InvalidOperationException(saveFailure.Message);
        }

        // The hidden directive stays with its page: shown in Expert mode, replayed on regeneration.
        if (!string.IsNullOrWhiteSpace(authorDirective))
        {
            await _storyRepository.SavePageDirectiveAsync(slotName, newPageIndex, authorDirective, ct);
            traces.Add(new AgentTraceInfo(
                GenerationTimeline.DirectiveAgent, "Donnée au narrateur, hors de l'action du joueur", authorDirective.Trim(), 0));
        }

        saveTimer.Stop();
        traces.Add(new AgentTraceInfo("Enregistrement", "Page enregistrée", $"Page {newPageIndex}", saveTimer.Elapsed.TotalMilliseconds));
        Ended(GenerationTimeline.Save, traces[^1]);

        // From here on, every agent runs on the analyst and opens its message with the same context
        // (bible › summary › intent › page): the model reads it once, then reuses it (design 2.E).
        var pageContext = AnalystPrompts.PageContext(
            world, summaryText, intentDescription, fullText, previousPage: latestPage.NarrativeText);

        // 3. Consistency agent (lot 10; decision Q15) — checks the page against the bible, the
        // previous page, the scene, what the characters wear and the facts gathered so far, and
        // corrects the faulty sentences. The code applies a correction only where it finds the
        // sentence once and the fix stays a fix; each one is shown under the page and can be undone.
        // First, so that every agent after it reads the corrected page.
        Started(GenerationTimeline.Consistency);
        var consistencyTimer = Stopwatch.StartNew();
        var consistencyUsage = new LlmUsage();
        var consistency = await GenerateConsistencyAsync(
            AnalystPrompts.Request(pageContext, "Cohérence", AnalystPrompts.Consistency(
                SceneFacts(sceneLine)
                    .Concat(CharacterRegister.AppearanceFacts(sceneCharacters))
                    .Concat(EstablishedFacts(register, storyState)),
                authorDirective)),
            analyst, consistencyUsage, ct);
        var corrected = PageCorrector.Apply(fullText, consistency?.Issues, authorDirective);
        if (corrected.Applied.Count > 0)
        {
            try
            {
                await _storyRepository.UpdatePageTextAsync(slotName, newPageIndex, corrected.Text, ct);
                await _storyRepository.SavePageCorrectionsAsync(slotName, newPageIndex, JsonSerializer.Serialize(corrected.Applied), ct);
                fullText = corrected.Text;
                pageContext = AnalystPrompts.PageContext(
                    world, summaryText, intentDescription, fullText, previousPage: latestPage.NarrativeText);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to save the consistency corrections for page {PageIndex}", newPageIndex);
            }
        }
        consistencyTimer.Stop();
        traces.Add(new AgentTraceInfo(
            "Cohérence", "Vérifie le texte contre les faits établis et corrige les phrases fautives",
            DescribeConsistency(consistency, corrected),
            consistencyTimer.Elapsed.TotalMilliseconds,
            analyst,
            Tokens(consistencyUsage).Prompt,
            Tokens(consistencyUsage).Completion));
        Ended(GenerationTimeline.Consistency, traces[^1]);

        // The page's own summary (step 3): the memory's first level, on the warm prefix.
        Started(GenerationTimeline.PageSummary);
        var pageSummary = await RunAgentAsync(
            AgentType.Summary, "Résumé de page", "Résume la page pour la mémoire de l'histoire",
            AnalystPrompts.Request(pageContext, "Résumé de page", AnalystPrompts.PageSummary()), analyst, ct);
        traces.Add(pageSummary);
        Ended(GenerationTimeline.PageSummary, pageSummary);
        if (_memory is not null && AnalystPrompts.CleanPageSummary(UsableOutput(pageSummary.Output)) is { } pageSummaryText)
            await _memory.SavePageSummaryAsync(slotName, newPageIndex, pageSummaryText, ct);

        // 4. Scene and characters agent (lots 3 and 7): it sees only the characters of the page and
        // proposes what the page changes; the code checks every proposal against the page and the
        // universe's lists, then applies it to the run's register and scene.
        Started(GenerationTimeline.Characters);
        var characterTimer = Stopwatch.StartNew();
        var characterUsage = new LlmUsage();
        var traits = CharacterSheet.OrDefault(world?.PersonalityTraits, CharacterSheet.DefaultPersonalityTraits);
        var fields = CharacterSheet.OrDefault(world?.AppearanceFields, CharacterSheet.DefaultAppearanceFields);
        // The played character is always in the scene: the page says « je » or « tu », rarely the name.
        var inScene = CharacterRegister.InScene(register, fullText)
            .Concat(register.Where(c => sceneBefore.Present?.Contains(c.Name) == true
                || (played is not null && StoryCharacters.SameCharacter(c.Name, played))))
            .DistinctBy(c => c.Name)
            .ToList();
        var others = register.Where(c => !inScene.Contains(c)).Select(c => c.Name).ToList();
        var report = await GenerateSceneReportAsync(
            AnalystPrompts.Request(pageContext, "Scène et personnages",
                AnalystPrompts.SceneAndCharacters(sceneLine, TimeModeHint(sceneSettings), inScene, others, fields, traits)),
            analyst, characterUsage, ct);
        var outcome = CharacterRegister.Apply(
            new RegisterInput(register, sceneBefore, sceneSettings, newPageIndex, fullText, traits, fields,
                [.. (world?.Locations ?? []).Select(l => l.Name)], played),
            report);
        characterTimer.Stop();
        traces.Add(new AgentTraceInfo(
            "Personnages", "Scène et personnages : propositions vérifiées par le code",
            (report is null ? "Réponse de l'agent illisible : seuls les personnages nommés dans la page sont marqués rencontrés.\n" : string.Empty)
                + outcome.Describe(sceneSettings),
            characterTimer.Elapsed.TotalMilliseconds,
            analyst,
            Tokens(characterUsage).Prompt,
            Tokens(characterUsage).Completion));
        Ended(GenerationTimeline.Characters, traces[^1]);

        // Full sheets before the player's first choice (author's rule of 29/11/2026): on page 1 every
        // sheet, later each character at their first appearance, gets a value for every appearance
        // field and every trait. Only empty values are filled; what the model leaves stays neutral.
        var registerAfter = outcome.Register;
        var toComplete = CharacterRegister.NeedingCompletion(
            registerAfter, register, newPageIndex, traits, fields, outcome.Scene.Present ?? [], played);
        if (toComplete.Count > 0)
        {
            Started(GenerationTimeline.Sheets);
            var sheetsTimer = Stopwatch.StartNew();
            var sheetsUsage = new LlmUsage();
            var completed = new List<string>();
            foreach (var group in toComplete.Chunk(CharacterRegister.CompletedPerCall))
            {
                var completion = await GenerateSheetCompletionAsync(
                    AnalystPrompts.Request(pageContext, "Fiches", AnalystPrompts.CompleteSheets(group, fields, traits)),
                    analyst, sheetsUsage, ct);
                if (completion is null)
                    completed.Add("Réponse de l'agent illisible : valeurs neutres pour " + string.Join(", ", group.Select(c => c.Name)) + ".");
                registerAfter = CharacterRegister.Complete(
                    registerAfter, [.. group.Select(c => c.Name)], completion, traits, fields, newPageIndex, completed);
            }

            sheetsTimer.Stop();
            traces.Add(new AgentTraceInfo(
                GenerationTimeline.SheetsAgent, "Complète les fiches avant le premier choix, puis à chaque première apparition",
                string.Join("\n", completed),
                sheetsTimer.Elapsed.TotalMilliseconds,
                analyst,
                Tokens(sheetsUsage).Prompt,
                Tokens(sheetsUsage).Completion));
            Ended(GenerationTimeline.Sheets, traces[^1]);
        }

        try
        {
            await _storyRepository.SavePageCharactersAsync(
                slotName, newPageIndex, JsonSerializer.Serialize(registerAfter), ct);
            await _storyRepository.SavePageSceneAsync(
                slotName, newPageIndex, JsonSerializer.Serialize(outcome.Scene), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist the register and scene for page {PageIndex}", newPageIndex);
        }

        // 5. Choice agent — proposes exactly 3 next-step options (structured output), persisted
        // for the UI. Best effort: the page is already saved, so a failure just yields fallbacks.
        Started(GenerationTimeline.Choices);
        var choiceTimer = Stopwatch.StartNew();
        var choiceUsage = new LlmUsage();
        var choices = await GenerateChoicesAsync(pageContext, analyst, choiceUsage, played, world?.NarrationPerson, ct);
        choiceTimer.Stop();
        try
        {
            await _storyRepository.SavePageChoicesAsync(
                slotName, newPageIndex, JsonSerializer.Serialize(choices), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist choices for page {PageIndex}", newPageIndex);
        }
        traces.Add(new AgentTraceInfo(
            "Choix", "Propose 3 suites possibles",
            string.Join("\n", choices.Select(c => $"• {c.Text} — {c.Description}")),
            choiceTimer.Elapsed.TotalMilliseconds,
            analyst,
            Tokens(choiceUsage).Prompt,
            Tokens(choiceUsage).Completion));
        Ended(GenerationTimeline.Choices, traces[^1]);

        // 6. Secret agent — tracks revealed/hidden information (structured), persisted. Hidden
        // secrets feed later pages' narrator for genuine continuity (see above).
        // The narrator's own notes when it wrote them (lot 9; decision Q14), else the agent guesses.
        Started(GenerationTimeline.Secrets);
        var secretTimer = Stopwatch.StartNew();
        var secretUsage = new LlmUsage();
        var fromNarrator = narratorNotes.Count > 0;
        var secrets = fromNarrator ? narratorNotes : await GenerateSecretsAsync(pageContext, analyst, secretUsage, ct);
        secretTimer.Stop();
        try
        {
            await _storyRepository.SavePageSecretsAsync(
                slotName, newPageIndex, JsonSerializer.Serialize(secrets), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist secrets for page {PageIndex}", newPageIndex);
        }
        traces.Add(new AgentTraceInfo(
            "Secrets", fromNarrator ? "Notes cachées écrites par le narrateur après sa page" : "Infos révélées + cachées (le narrateur n'a pas écrit de notes)",
            string.Join("\n", secrets.Select(s => $"• [{s.Category}] {(s.IsRevealed ? "révélé" : "caché")} — {s.Content}")),
            secretTimer.Elapsed.TotalMilliseconds,
            fromNarrator ? chosenModel : analyst,
            Tokens(secretUsage).Prompt,
            Tokens(secretUsage).Completion));
        Ended(GenerationTimeline.Secrets, traces[^1]);

        // 7. Image — two-stage: an ImagePrompt agent turns the page into a visual prompt, then the
        // chosen image model renders it. Only when the user picked an image model; best-effort.
        if (_imageGenerator.CanHandle(imageModel))
        {
            Started(GenerationTimeline.Image);
            var imageTimer = Stopwatch.StartNew();
            var (imagePath, imagePrompt) = await GenerateImageAsync(
                slotName, newPageIndex, fullText, pageContext, imageModel!, analyst, ct);
            imageTimer.Stop();
            if (imagePath is not null)
            {
                try
                {
                    await _storyRepository.SavePageImageAsync(slotName, newPageIndex, imagePath, imagePrompt, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to persist image for page {PageIndex}", newPageIndex);
                }
            }
            traces.Add(new AgentTraceInfo(
                "Image", "Prompt visuel + génération",
                imagePath is not null ? $"{imagePath}\n« {imagePrompt} »" : $"(échec) prompt : {imagePrompt}",
                imageTimer.Elapsed.TotalMilliseconds,
                analyst));
            Ended(GenerationTimeline.Image, traces[^1]);
        }

        // A chapter whose last page this is closes now (decision D8): its summary and the new global
        // summary are ready for the next page, whose narrator then starts at once.
        if (_memory is not null && await _memory.WillCloseChapterAsync(slotName, newPageIndex, ct))
        {
            try
            {
                Started(GenerationTimeline.Chapter);
                var closing = await _memory.CatchUpAsync(slotName, world, newPageIndex, AnalystRunner(analyst), ct);
                traces.AddRange(closing);
                Ended(GenerationTimeline.Chapter, new AgentTraceInfo(
                    "Clôture du chapitre", "Résumé du chapitre et résumé global",
                    string.Join("\n\n", closing.Select(t => t.Output)), closing.Sum(t => t.DurationMs), analyst,
                    Sum(closing, t => t.PromptTokens), Sum(closing, t => t.CompletionTokens)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to update the story memory after page {PageIndex}", newPageIndex);
            }
        }

        // Persist the Expert traces — best effort: the page is already saved.
        try
        {
            var expertJson = JsonSerializer.Serialize(traces);
            await _storyRepository.SavePageExpertDataAsync(slotName, newPageIndex, expertJson, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist expert data for page {PageIndex}", newPageIndex);
        }

        _logger.LogInformation(
            "Multi-agent page saved. SlotName: {SlotName}, PageIndex: {PageIndex}, Agents: {AgentCount}",
            slotName, newPageIndex, traces.Count);
    }

    /// <summary>
    /// Runs a single non-streaming analysis agent and captures its output as a trace.
    /// Agent failures are recorded in the trace rather than thrown, so one weak agent
    /// never aborts the page. The message comes complete from <see cref="AnalystPrompts"/>.
    /// </summary>
    private async Task<AgentTraceInfo> RunAgentAsync(
        AgentType agent, string displayName, string role, string userPrompt, string model, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        var usage = new LlmUsage();
        var request = await AnalystRequestAsync(agent, userPrompt, model, ct, usage);

        string output;
        try
        {
            var result = await _llmClient.GenerateAsync(request, ct);
            output = result switch
            {
                Result<LlmResponse>.Success s => s.Value.Content,
                Result<LlmResponse>.Failure f => $"(agent indisponible : {f.Message})",
                _ => "(aucune sortie)"
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // genuine user cancellation
        }
        catch (Exception ex)
        {
            // A weak/slow agent (timeout, retries exhausted, …) must never abort the page.
            _logger.LogWarning(ex, "Agent {Agent} failed: {Message}", agent, ex.Message);
            output = $"(agent en échec : {ex.Message})";
        }

        timer.Stop();
        Observe(request, usage);
        return new AgentTraceInfo(
            displayName, role, output, timer.Elapsed.TotalMilliseconds, model, Tokens(usage).Prompt, Tokens(usage).Completion);
    }

    /// <summary>The memory's way to run an analysis agent on the analyst.</summary>
    private AgentRunner AnalystRunner(string analyst)
        => (agent, displayName, role, prompt, ct) => RunAgentAsync(agent, displayName, role, prompt, analyst, ct);

    /// <summary>Calibrates the token estimate on what the server counted.</summary>
    private void Observe(LlmRequest request, LlmUsage usage)
    {
        if (usage.HasData && request.Metadata.TryGetValue("llm.model", out var model) && model is string id)
            _estimator.Observe(id, request.SystemPrompt.Length + request.UserPrompt.Length, usage.PromptTokens);
    }

    /// <summary>
    /// The context a model works with: what LM Studio loaded it with, else a cautious default for a
    /// local model, or a cloud deployment's large window.
    /// </summary>
    private int ContextLength(string model)
        => _lmStudio?.Find(model)?.LoadedContextLength
           ?? (Narratum.Llm.Azure.AzureModelRef.IsAzureModel(model) ? CloudContext : DefaultLocalContext);

    /// <summary>
    /// The author's hidden directive, after the player's action: a context, a hidden action or an
    /// event the page must weave in, without announcing it. Nothing when there is none, so the
    /// prompt of an ordinary page is unchanged.
    /// </summary>
    internal static string AuthorDirectiveSection(string? directive)
        => string.IsNullOrWhiteSpace(directive)
            ? string.Empty
            : "\n\nCONSIGNE CACHÉE DE L'AUTEUR POUR CETTE PAGE (un contexte, une action cachée ou un événement à "
              + "intégrer au récit ; ne la cite pas, ne l'annonce pas, fais-la exister par ce qui arrive) :\n« "
              + directive.Trim() + " »";

    /// <summary>
    /// The end of the narrator's prompt: the player's choice, or, when the story goes on alone,
    /// where exactly the previous page stops.
    /// </summary>
    internal static string NarratorTail(string intentDescription, int previousPageIndex, string previousPageText)
        => intentDescription.Trim() == AutoContinueIntent && !string.IsNullOrWhiteSpace(previousPageText)
            ? ContinueSection(previousPageIndex, previousPageText)
            : PlayerActionSection(intentDescription);

    /// <summary>
    /// « Continuer seul »: no choice to carry out, so the page is anchored on the last lines of the
    /// previous one. Given as a player's choice (« Poursuis naturellement le récit »), the order had
    /// nothing concrete to hold on to, and the narrator fell back on the most detailed scene it had:
    /// the opening, told in the global summary.
    /// </summary>
    internal static string ContinueSection(int previousPageIndex, string previousPageText)
        => "\n\nAUCUN CHOIX DU JOUEUR POUR CETTE PAGE : l'histoire continue d'elle-même.\n"
           + $"Reprends exactement là où s'arrête la page {previousPageIndex} — même lieu, même instant, mêmes personnages. "
           + "Elle se termine ainsi :\n« " + NarrativeCleanup.Ending(previousPageText, ContinueAnchorChars) + " »\n"
           + "Écris ce qui se passe juste après et fais avancer cette scène. Ne recommence pas l'histoire, "
           + "ne reviens pas à une scène passée et ne répète pas ce passage.";

    /// <summary>
    /// What the player chose, last in the narrator's prompt and as an order. Seen live on
    /// 29/11/2026: given only as one « Intention » line at the top, under the end of the previous
    /// page, the bible and the summary, it was ignored — asked to accept and leave, the heroine
    /// hesitated in the workshop for two pages.
    /// </summary>
    internal static string PlayerActionSection(string intentDescription)
        => "\n\nCE QUE LE JOUEUR A CHOISI POUR CETTE PAGE :\n« " + intentDescription.Trim() + " »\n"
           + "Écris la suite immédiate de la fin de la page précédente : ce choix se réalise dans cette page, "
           + "dès les premières lignes, puis montre ce qu'il déclenche. Ne le remets pas en question, ne le "
           + "repousse pas et ne reviens pas sur ce qui précède.";

    /// <summary>
    /// What the story has established about its characters: the facts of their sheets
    /// (« Livia : marche pieds nus… »), then those of the story state.
    /// </summary>
    private static IEnumerable<string> EstablishedFacts(IReadOnlyList<CharacterProfile> roster, StoryState state)
        => roster.SelectMany(c => c.KeyFacts.Select(f => $"{c.Name} : {f}"))
            .Concat(state.Characters.Values.SelectMany(c => c.KnownFacts));

    /// <summary>A token total over several traces, null when none had a count.</summary>
    private static int? Sum(IEnumerable<AgentTraceInfo> traces, Func<AgentTraceInfo, int?> tokens)
    {
        var counted = traces.Select(tokens).Where(t => t is not null).ToList();
        return counted.Count == 0 ? null : counted.Sum();
    }

    /// <summary>A usage as trace fields: nulls when the server gave no count.</summary>
    private static (int? Prompt, int? Completion) Tokens(LlmUsage usage)
        => usage.HasData ? (usage.PromptTokens, usage.CompletionTokens) : (null, null);

    /// <summary>
    /// An analysis agent's request: the shared system prompt, its message, its own parameters.
    /// The same system prompt for every agent is what lets the server reuse the prefix.
    /// </summary>
    private async Task<LlmRequest> AnalystRequestAsync(
        AgentType agent, string userPrompt, string model, CancellationToken ct, LlmUsage? usage = null)
    {
        var metadata = new Dictionary<string, object>
        {
            ["llm.agentType"] = agent,
            ["llm.model"] = model
        };
        if (usage is not null)
            metadata[LlmUsage.MetadataKey] = usage;

        return new LlmRequest(AnalystPrompts.System, userPrompt, await ParametersAsync(agent, model, null, ct), metadata);
    }

    /// <summary>The analyst for a page: the one chosen, or the writer when none is.</summary>
    private string ResolveAnalyst(string? analystModel, string writer)
        => string.IsNullOrWhiteSpace(analystModel) ? writer : _modelSelector.NormalizeOrDefault(analystModel);

    /// <summary>
    /// An agent's output worth passing on to other prompts: null when the agent failed, so a
    /// failure message never ends up in a prompt as if it were the summary.
    /// </summary>
    private static string? UsableOutput(string? output)
        => string.IsNullOrWhiteSpace(output) || output.StartsWith("(agent", StringComparison.Ordinal)
                                             || output.StartsWith("(aucune sortie", StringComparison.Ordinal)
            ? null
            : output.Trim();

    /// <summary>
    /// The analysts' shared context for an existing page, when an agent runs again on it alone:
    /// the summary its generation used, when the Expert traces kept it.
    /// </summary>
    private async Task<string> PageContextAsync(string slotName, Core.PageSnapshot page, CancellationToken ct)
    {
        var world = await GetStoryWorldAsync(slotName, ct);
        var summary = _memory is null
            ? UsableOutput((await GetAgentTraceAsync(slotName, page.PageIndex, ct)).FirstOrDefault(t => t.Agent == "Résumé")?.Output)
            : (await _memory.LoadAsync(slotName, ct)).SummaryTextBefore(page.PageIndex);
        var previous = page.PageIndex > 0 && await _storyRepository.LoadPageAsync(slotName, page.PageIndex - 1, ct)
            is Result<Core.PageSnapshot>.Success p
            ? p.Value.NarrativeText
            : null;
        return AnalystPrompts.PageContext(world, summary, page.IntentDescription, page.NarrativeText, previous);
    }

    /// <summary>
    /// The parameters of one agent's request: its own temperature, then the model's profile, then —
    /// for the narrator only — the author's settings for this page.
    /// </summary>
    private async Task<LlmParameters> ParametersAsync(
        AgentType agent, string model, SamplingOverride? pageOverride, CancellationToken ct)
    {
        var agentTemperature = _temperatures.GetTemperature(agent);
        return _profiles is null
            ? LlmParameters.Default with { Temperature = agentTemperature }
            : await _profiles.BuildAsync(model, agent, agentTemperature, pageOverride, ct);
    }

    /// <inheritdoc />
    public async Task<string> SuggestImagePromptAsync(
        string slotName, int pageIndex, string? textModel = null, CancellationToken ct = default)
    {
        // Prefer the prompt that produced the current illustration, so the author edits what
        // they can actually see. A failed attempt persists none, hence the fallback.
        var stored = await _storyRepository.GetPageImagePromptAsync(slotName, pageIndex, ct);
        if (!string.IsNullOrWhiteSpace(stored))
            return stored;

        var loadResult = await _storyRepository.LoadPageAsync(slotName, pageIndex, ct);
        if (loadResult is not Result<Core.PageSnapshot>.Success success)
            return string.Empty;

        var page = success.Value;
        var analyst = _modelSelector.NormalizeOrDefault(string.IsNullOrWhiteSpace(textModel) ? page.ModelUsed : textModel);

        return await DeriveImagePromptAsync(await PageContextAsync(slotName, page, ct), page.NarrativeText, analyst, ct);
    }

    /// <inheritdoc />
    public async Task<Result<string>> RegeneratePageImageAsync(
        string slotName, int pageIndex, string imageModel, string? imagePromptOverride = null,
        string? textModel = null, CancellationToken ct = default)
    {
        if (!_imageGenerator.CanHandle(imageModel))
            return Result<string>.Fail("Aucun modèle d'image sélectionné.");

        var loadResult = await _storyRepository.LoadPageAsync(slotName, pageIndex, ct);
        if (loadResult is Result<Core.PageSnapshot>.Failure loadFailure)
            return Result<string>.Fail(loadFailure.Message);

        var page = ((Result<Core.PageSnapshot>.Success)loadResult).Value;

        // With no override, re-derive the prompt from the page text: a failed first attempt
        // persists no prompt, so there is nothing to reuse.
        var analyst = _modelSelector.NormalizeOrDefault(string.IsNullOrWhiteSpace(textModel) ? page.ModelUsed : textModel);
        var context = string.IsNullOrWhiteSpace(imagePromptOverride)
            ? await PageContextAsync(slotName, page, ct)
            : string.Empty;
        var (imagePath, imagePrompt) = await GenerateImageAsync(
            slotName, pageIndex, page.NarrativeText, context, imageModel, analyst, ct, imagePromptOverride);

        if (imagePath is null)
            return Result<string>.Fail("La génération de l'illustration a échoué.");

        await _storyRepository.SavePageImageAsync(slotName, pageIndex, imagePath, imagePrompt, ct);
        _logger.LogInformation("Regenerated image for {SlotName} page {PageIndex}", slotName, pageIndex);

        return Result<string>.Ok(imagePath);
    }

    /// <inheritdoc />
    public Task<int> TruncateAfterAsync(string slotName, int pageIndex, CancellationToken ct = default)
        => _storyRepository.TruncatePagesAfterAsync(slotName, pageIndex, ct);

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<StoryChoice>>> RegeneratePageChoicesAsync(
        string slotName, int pageIndex, string? model = null, CancellationToken ct = default)
    {
        var loadResult = await _storyRepository.LoadPageAsync(slotName, pageIndex, ct);
        if (loadResult is Result<Core.PageSnapshot>.Failure loadFailure)
            return Result<IReadOnlyList<StoryChoice>>.Fail(loadFailure.Message);

        var page = ((Result<Core.PageSnapshot>.Success)loadResult).Value;
        var chosenModel = _modelSelector.NormalizeOrDefault(model ?? page.ModelUsed);

        var world = await GetStoryWorldAsync(slotName, ct);
        var choices = await GenerateChoicesAsync(
            await PageContextAsync(slotName, page, ct), chosenModel, null, world?.PlayedCharacter, world?.NarrationPerson, ct);
        await _storyRepository.SavePageChoicesAsync(
            slotName, pageIndex, JsonSerializer.Serialize(choices), ct);

        _logger.LogInformation("Regenerated choices for {SlotName} page {PageIndex}", slotName, pageIndex);

        return Result<IReadOnlyList<StoryChoice>>.Ok(choices);
    }

    /// <inheritdoc />
    public Task UpdatePageTextAsync(
        string slotName, int pageIndex, string narrativeText, CancellationToken ct = default)
        => _storyRepository.UpdatePageTextAsync(slotName, pageIndex, narrativeText, ct);

    /// <inheritdoc />
    public Task RenameStoryAsync(string slotName, string displayName, CancellationToken ct = default)
        => _storyRepository.RenameStoryAsync(slotName, displayName, ct);

    /// <summary>A universe rendered as the bible the prompts consume.</summary>
    private static StoryWorld ToWorld(Core.Universe u) => new(
        u.Name,
        u.GenreStyle,
        u.Description,
        u.NarrativeStyle,
        Deserialize<Models.WorldCharacter>(u.SerializedCharacters),
        Deserialize<Models.WorldPlace>(u.SerializedLocations),
        u.Prologue,
        u.Objective,
        u.NarratorRules,
        Deserialize<string>(u.SerializedAppearanceFields) is { Count: > 0 } fields ? fields : null,
        Deserialize<string>(u.SerializedPersonalityTraits) is { Count: > 0 } traits ? traits : null,
        UniverseService.SceneSettingsOf(u.SerializedSceneSettings),
        u.NarrationPerson);

    /// <summary>
    /// A run's page 0: its character register (the universe's sheets, nobody met yet) and its scene
    /// (the start of the clock and the starting place), lots 3 and 7.
    /// </summary>
    private async Task SeedRunAsync(string slotName, StoryWorld world, CancellationToken ct)
    {
        await _storyRepository.SavePageCharactersAsync(
            slotName, 0, JsonSerializer.Serialize(CharacterRegister.Seed(world.Characters)), ct);
        await _storyRepository.SavePageSceneAsync(
            slotName, 0, JsonSerializer.Serialize(SceneState.Start(world.Scene ?? SceneSettings.Default)), ct);
    }

    private static IReadOnlyList<T> Deserialize<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<T>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<Result<StoryRun>> StartRunAsync(string universeId, string? playedCharacter = null, CancellationToken ct = default)
    {
        var universe = await _universes.GetAsync(universeId, ct);
        if (universe is null)
            return Result<StoryRun>.Fail("Cet univers n'existe plus.");

        // Only a character marked playable can be played (lot 4); none means a story of the group.
        var playable = (ToWorld(universe).Characters ?? []).Where(c => c.Playable).Select(c => c.Name).ToList();
        var played = string.IsNullOrWhiteSpace(playedCharacter)
            ? null
            : playable.FirstOrDefault(n => string.Equals(n, playedCharacter.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(playedCharacter) && played is null)
            return Result<StoryRun>.Fail($"« {playedCharacter} » n'est pas un personnage jouable de cet univers.");

        var world = ToWorld(universe);
        var characters = world.Characters ?? [];

        var request = new StoryCreationRequest(
            universe.Name,
            universe.GenreStyle,
            [.. characters.Select(c => (c.Name, (string?)c.Description))],
            universe.Description,
            universe.NarrativeStyle,
            [.. (world.Locations ?? []).Select(l => (l.Name, (string?)l.Description))],
            universe.DefaultModel,
            universe.Prologue,
            universe.Objective,
            universe.NarratorRules,
            characters,
            world.AppearanceFields,
            world.PersonalityTraits,
            world.Scene,
            world.NarrationPerson,
            played);

        var slotName = $"story-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var created = await CreateStoryAsync(slotName, request, ct);
        if (created is Result<string>.Failure failure)
            return Result<StoryRun>.Fail(failure.Message);

        await _storyRepository.SetStoryUniverseAsync(slotName, universeId, ct);

        var stories = await _storyRepository.ListStoriesAsync(ct);
        var runCount = stories.Count(s => s.UniverseId == universeId);
        await _storyRepository.RenameStoryAsync(slotName, $"{universe.Name} — partie {runCount}", ct);

        _logger.LogInformation("Started run {Slot} of universe {UniverseId}", slotName, universeId);

        return Result<StoryRun>.Ok(new StoryRun(slotName, universe.OpeningAction));
    }

    /// <inheritdoc />
    public async Task<Result<StoryRun>> DuplicateStoryAsync(
        string sourceSlotName, CancellationToken ct = default)
    {
        // The seed page carries the starting state; everything written after it belongs to the
        // run we're leaving behind.
        var seedResult = await _storyRepository.LoadPageAsync(sourceSlotName, 0, ct);
        if (seedResult is Result<Core.PageSnapshot>.Failure seedFailure)
            return Result<StoryRun>.Fail(seedFailure.Message);

        var seed = ((Result<Core.PageSnapshot>.Success)seedResult).Value;
        var world = await GetStoryWorldAsync(sourceSlotName, ct);
        var sourceName = await _storyRepository.GetDisplayNameAsync(sourceSlotName, ct);

        var stories = await _storyRepository.ListStoriesAsync(ct);
        var genre = world?.GenreStyle
            ?? stories.FirstOrDefault(s => s.SlotName == sourceSlotName)?.GenreStyle
            ?? string.Empty;

        var newSlotName = $"story-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var createResult = await _storyRepository.CreateStoryAsync(
            newSlotName,
            world?.WorldName ?? sourceName,
            genre,
            string.IsNullOrWhiteSpace(world?.NarrativeStyle) ? genre : $"{genre} — {world!.NarrativeStyle}",
            seed.State,
            seed.NarrativeText,
            seed.ModelUsed,
            ct);

        if (createResult is Result<StoryMetadata>.Failure createFailure)
            return Result<StoryRun>.Fail(createFailure.Message);

        if (world is not null)
        {
            await _storyRepository.SaveStoryWorldAsync(newSlotName, JsonSerializer.Serialize(world), ct);
            await SeedRunAsync(newSlotName, world, ct);
        }

        await _storyRepository.RenameStoryAsync(newSlotName, NextRunName(sourceName, stories), ct);

        // Page 1's intent is the opening action the author gave this universe; replaying it is
        // what makes the new run start the same way before drifting.
        var openingIntent = await GetOpeningIntentAsync(sourceSlotName, ct);

        _logger.LogInformation("Duplicated {Source} into {Target}", sourceSlotName, newSlotName);

        return Result<StoryRun>.Ok(new StoryRun(newSlotName, openingIntent));
    }

    /// <summary>The opening action of a story — the intent recorded on its first written page.</summary>
    private async Task<string?> GetOpeningIntentAsync(string slotName, CancellationToken ct)
    {
        var result = await _storyRepository.LoadPageAsync(slotName, 1, ct);

        return result is Result<Core.PageSnapshot>.Success success
            && !string.IsNullOrWhiteSpace(success.Value.IntentDescription)
                ? success.Value.IntentDescription
                : null;
    }

    /// <summary>« Titre » → « Titre — partie 2 », en évitant les collisions.</summary>
    private static string NextRunName(string sourceName, IReadOnlyList<Core.StoryEntry> stories)
    {
        const string separator = " — partie ";

        var baseName = sourceName;
        var separatorIndex = sourceName.LastIndexOf(separator, StringComparison.Ordinal);
        if (separatorIndex > 0)
            baseName = sourceName[..separatorIndex];

        var taken = stories
            .Select(s => s.DisplayName)
            .Where(n => n is not null && n.StartsWith(baseName, StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        for (var run = 2; run < 100; run++)
        {
            var candidate = $"{baseName}{separator}{run}";
            if (!taken.Contains(candidate))
                return candidate;
        }

        return $"{baseName}{separator}{DateTime.UtcNow:HHmmss}";
    }

    /// <summary>
    /// Two-stage image generation: an ImagePrompt agent turns the page into a visual prompt (using
    /// the text model), then the chosen image model renders it and the bytes are saved to a file.
    /// Returns the served image URL (or null on failure) and the prompt used.
    /// </summary>
    private async Task<(string? Path, string Prompt)> GenerateImageAsync(
        string slotName, int pageIndex, string pageText, string context, string imageModel, string textModel,
        CancellationToken ct, string? explicitPrompt = null)
    {
        // An author-supplied prompt wins: no point asking the agent to rewrite what they typed.
        var imagePrompt = string.IsNullOrWhiteSpace(explicitPrompt)
            ? await DeriveImagePromptAsync(context, pageText, textModel, ct)
            : explicitPrompt.Trim();

        var result = await _imageGenerator.GenerateAsync(imagePrompt, imageModel, ct);
        if (result is Result<ImageResult>.Success success)
        {
            try
            {
                var path = await _imageStorage.SaveAsync(
                    slotName, pageIndex, success.Value.Bytes, success.Value.FileExtension, ct);
                return (path, imagePrompt);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to save generated image file for page {PageIndex}", pageIndex);
            }
        }
        else if (result is Result<ImageResult>.Failure failure)
        {
            _logger.LogWarning("Image generation failed: {Message}", failure.Message);
        }

        return (null, imagePrompt);
    }

    /// <summary>
    /// Reads the world bible a run writes against. Returns null for stories created before it was
    /// persisted (or when the blob can't be read) — every caller degrades to the previous behaviour.
    /// </summary>
    private async Task<StoryWorld?> GetStoryWorldAsync(string slotName, CancellationToken ct)
    {
        try
        {
            // The snapshot taken when the run started wins. A story must keep writing against the
            // setting it began with: retouching a universe is meant to shape the *next* run, not to
            // rewrite what an existing one was built on. The live universe is only the fallback,
            // for runs whose snapshot is missing.
            var json = await _storyRepository.GetStoryWorldAsync(slotName, ct);
            if (!string.IsNullOrWhiteSpace(json))
                return JsonSerializer.Deserialize<StoryWorld>(json);

            var universeId = await _storyRepository.GetStoryUniverseAsync(slotName, ct);
            if (string.IsNullOrWhiteSpace(universeId))
                return null;

            var universe = await _universes.GetAsync(universeId, ct);
            return universe is null ? null : ToWorld(universe);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read the world bible for {SlotName}", slotName);
            return null;
        }
    }

    /// <summary>
    /// The setting a run started from, for display: its own frozen snapshot, or the universe it
    /// points at when it has none.
    /// </summary>
    public Task<StoryWorld?> GetRunWorldAsync(string slotName, CancellationToken ct = default)
        => GetStoryWorldAsync(slotName, ct);

    /// <summary>
    /// Runs the ImagePrompt agent to turn a page into a visual prompt, falling back to the
    /// narrative itself when the agent produces nothing usable.
    /// </summary>
    private async Task<string> DeriveImagePromptAsync(string context, string pageText, string textModel, CancellationToken ct)
    {
        var promptAgent = await RunAgentAsync(
            AgentType.ImagePrompt, "Prompt d'image", "Texte → prompt visuel",
            AnalystPrompts.Request(context, "Prompt d'image", AnalystPrompts.ImagePrompt()), textModel, ct);

        // Fallback: the page itself.
        return UsableOutput(promptAgent.Output)
            ?? (pageText.Length > 400 ? pageText[..400] : pageText);
    }

    /// <summary>
    /// Generates the structured secrets for a page — a mix of revealed (the reader just learned
    /// them) and hidden (only the narrator knows; setups for future twists) information.
    /// </summary>
    private async Task<IReadOnlyList<StorySecret>> GenerateSecretsAsync(
        string context, string model, LlmUsage? usage, CancellationToken ct)
    {
        var request = await AnalystRequestAsync(
            AgentType.Secret, AnalystPrompts.Request(context, "Secrets", AnalystPrompts.Secrets()), model, ct, usage);

        try
        {
            var result = await _llmClient.GenerateStructuredAsync<SecretSet>(request, ct);
            if (result is Result<SecretSet>.Success success)
                // The prompt asks for 0 to 3; seen live, a model can return 6. Hidden ones are fed
                // back to the narrator on every later page, so they must not pile up.
                return [.. StorySecrets.Clean(success.Value.Secrets).Take(MaxSecretsPerPage)];

            _logger.LogWarning("Secret agent produced no valid structured output");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Secret agent failed");
        }

        return [];
    }

    /// <summary>
    /// The hidden secrets of the chapters closed before <paramref name="nextPage"/>, the most recent
    /// <see cref="MaxHiddenSecrets"/>: a list that only changes when a chapter closes.
    /// </summary>
    private static IReadOnlyList<string> ClosedChapterSecrets(StoryMemoryView memory, int nextPage)
    {
        var closedUpTo = memory.Chapters.LastOrDefault(c => c.LastPage < nextPage)?.LastPage ?? -1;
        return [.. memory.Pages
            .Where(p => p.PageIndex <= closedUpTo)
            .SelectMany(StoryContextAssembler.HiddenSecretsOf)
            .Distinct()
            .TakeLast(MaxHiddenSecrets)];
    }

    /// <summary>
    /// Accumulates the hidden secrets (IsRevealed = false) from every prior page, so they can be
    /// fed back into the narrator prompt for continuity.
    /// </summary>
    private async Task<IReadOnlyList<string>> GetHiddenSecretsAsync(string slotName, CancellationToken ct)
    {
        var allJson = await _storyRepository.GetAllPageSecretsAsync(slotName, ct);
        var hidden = new List<string>();

        foreach (var json in allJson ?? [])
        {
            try
            {
                var secrets = JsonSerializer.Deserialize<List<StorySecret>>(json);
                if (secrets is null)
                    continue;

                hidden.AddRange(secrets
                    .Where(s => !s.IsRevealed && !string.IsNullOrWhiteSpace(s.Content))
                    .Select(s => s.Content));
            }
            catch (JsonException)
            {
                // Skip a malformed page's secrets.
            }
        }

        // The most recent ones: older setups have had their pages to surface, and the list would
        // otherwise grow with every page (29 secrets, ~1 200 tokens, by page 18 on 29/11/2026).
        return [.. hidden.Distinct().TakeLast(MaxHiddenSecrets)];
    }

    /// <summary>
    /// Proposes the next-step choices via structured output, always normalized to exactly three
    /// so the UI is stable even when a small local model returns too few or malformed options.
    /// </summary>
    private async Task<IReadOnlyList<StoryChoice>> GenerateChoicesAsync(
        string context, string model, LlmUsage? usage, string? played, string? person, CancellationToken ct)
    {
        var request = await AnalystRequestAsync(
            AgentType.Choice, AnalystPrompts.Request(context, "Choix", AnalystPrompts.Choices(played, person)), model, ct, usage);

        try
        {
            var result = await _llmClient.GenerateStructuredAsync<ProposedChoices>(request, ct);
            if (result is Result<ProposedChoices>.Success success)
                return StoryChoices.NormalizeToThree(success.Value.Choices);

            _logger.LogWarning("Choice agent produced no valid structured output; using fallback choices");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Choice agent failed; using fallback choices");
        }

        return StoryChoices.NormalizeToThree(null);
    }

    /// <summary>
    /// The scene and characters agent's report (lots 3 and 7), or null when it gave nothing usable:
    /// the register then only marks the characters the page names as met.
    /// </summary>
    private async Task<SceneReport?> GenerateSceneReportAsync(string prompt, string model, LlmUsage? usage, CancellationToken ct)
    {
        var request = await AnalystRequestAsync(AgentType.Character, prompt, model, ct, usage);

        try
        {
            var result = await _llmClient.GenerateStructuredAsync<SceneReport>(request, ct);
            if (result is Result<SceneReport>.Success success)
                return success.Value;

            _logger.LogWarning("Scene and characters agent produced no valid structured output");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scene and characters agent failed");
        }

        return null;
    }

    /// <summary>The consistency agent's report, or null when it gave nothing usable (the page stays as written).</summary>
    private async Task<ConsistencyReport?> GenerateConsistencyAsync(string prompt, string model, LlmUsage? usage, CancellationToken ct)
    {
        var request = await AnalystRequestAsync(AgentType.Consistency, prompt, model, ct, usage);

        try
        {
            var result = await _llmClient.GenerateStructuredAsync<ConsistencyReport>(request, ct);
            if (result is Result<ConsistencyReport>.Success success)
                return success.Value;

            _logger.LogWarning("Consistency agent produced no valid structured output");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Consistency agent failed");
        }

        return null;
    }

    /// <summary>The consistency trace: what was found, corrected and refused.</summary>
    internal static string DescribeConsistency(ConsistencyReport? report, CorrectionOutcome outcome)
    {
        if (report is null)
            return "Réponse de l'agent illisible : la page reste telle qu'écrite.";
        if (report.Issues is not { Count: > 0 })
            return "Aucune incohérence.";

        var lines = outcome.Applied
            .Select(c => $"✓ corrigé : « {c.Original} » → « {c.Corrected} » ({c.Reason})")
            .Concat(outcome.Rejected.Select(r => $"✗ écarté : {r}"));
        return string.Join("\n", lines);
    }

    /// <summary>The sheets agent's completion, or null when it gave nothing usable (values then stay neutral).</summary>
    private async Task<SheetCompletion?> GenerateSheetCompletionAsync(string prompt, string model, LlmUsage? usage, CancellationToken ct)
    {
        var request = await AnalystRequestAsync(AgentType.Character, prompt, model, ct, usage);

        try
        {
            var result = await _llmClient.GenerateStructuredAsync<SheetCompletion>(request, ct);
            if (result is Result<SheetCompletion>.Success success)
                return success.Value;

            _logger.LogWarning("Sheets agent produced no valid structured output");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Sheets agent failed");
        }

        return null;
    }

    /// <summary>The scene at the end of a page (lot 7), or null when none was stored.</summary>
    public async Task<SceneState?> GetPageSceneAsync(string slotName, int pageIndex, CancellationToken ct = default)
    {
        var json = await _storyRepository.GetPageSceneAsync(slotName, pageIndex, ct);
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<SceneState>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Where the scene stands, given to the narrator just before the player's action: the time,
    /// the place and who is there (lot 7). Nothing when the scene is unknown.
    /// </summary>
    internal static string SceneSection(string? sceneLine)
        => sceneLine is null
            ? string.Empty
            : "\n\nÉTAT DE LA SCÈNE À LA FIN DE LA PAGE PRÉCÉDENTE : " + sceneLine + ".";

    /// <summary>
    /// The state of the characters in the scene, for the narrator (lot 5): what they wear, their
    /// personality, their secret. Nothing when nobody is in the scene.
    /// </summary>
    internal static string SceneCharactersSection(string? description)
        => description is null
            ? string.Empty
            : "\n\nPERSONNAGES EN SCÈNE, TELS QU'ILS SONT À LA FIN DE LA PAGE PRÉCÉDENTE (respecte ce qu'ils portent ; un "
              + "changement de tenue doit être écrit ; leur personnalité guide leurs réactions) :" + description;

    /// <summary>The scene at the start of the page, as one fact for the consistency agent.</summary>
    private static IEnumerable<string> SceneFacts(string? sceneLine)
        => sceneLine is null ? [] : [$"Au début de la page — {sceneLine}"];

    /// <summary>How the universe tells time, for the scene agent.</summary>
    private static string TimeModeHint(SceneSettings settings)
        => settings.IsCalendar ? "temps compté en dates et heures" : "temps compté en jours et moments de la journée";

    /// <summary>
    /// Reads the per-agent traces stored for a page (Expert mode).
    /// </summary>
    public async Task<IReadOnlyList<AgentTraceInfo>> GetAgentTraceAsync(
        string slotName, int pageIndex, CancellationToken ct = default)
    {
        var json = await _storyRepository.GetPageExpertDataAsync(slotName, pageIndex, ct);
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<AgentTraceInfo>();

        try
        {
            return JsonSerializer.Deserialize<List<AgentTraceInfo>>(json) ?? (IReadOnlyList<AgentTraceInfo>)Array.Empty<AgentTraceInfo>();
        }
        catch (JsonException)
        {
            return Array.Empty<AgentTraceInfo>();
        }
    }

    /// <summary>
    /// Reads the next-step choices stored for a page, normalized to exactly three.
    /// </summary>
    public async Task<IReadOnlyList<StoryChoice>> GetPageChoicesAsync(
        string slotName, int pageIndex, CancellationToken ct = default)
    {
        var json = await _storyRepository.GetPageChoicesAsync(slotName, pageIndex, ct);
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<StoryChoice>();

        try
        {
            return JsonSerializer.Deserialize<List<StoryChoice>>(json) ?? (IReadOnlyList<StoryChoice>)Array.Empty<StoryChoice>();
        }
        catch (JsonException)
        {
            return Array.Empty<StoryChoice>();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CharacterProfile>> CorrectCharacterAsync(
        string slotName, int pageIndex, string name, CharacterCorrection correction, CancellationToken ct = default)
        => UpdateRegisterAsync(slotName, pageIndex, r => CharacterRegister.Correct(r, name, correction, pageIndex), null, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CharacterProfile>> MergeCharactersAsync(
        string slotName, int pageIndex, string keep, string absorb, CancellationToken ct = default)
        => UpdateRegisterAsync(
            slotName, pageIndex, r => CharacterRegister.Merge(r, keep, absorb, pageIndex),
            s => CharacterRegister.RenameInScene(s, absorb, keep), ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CharacterProfile>> RemoveCharacterAsync(
        string slotName, int pageIndex, string name, CancellationToken ct = default)
        => UpdateRegisterAsync(
            slotName, pageIndex, r => CharacterRegister.Remove(r, name), s => CharacterRegister.RenameInScene(s, name, null), ct);

    /// <summary>
    /// A change by hand to a page's register (lot 6), and to its scene when a name goes: the next
    /// page starts from it, as from the agent's work.
    /// </summary>
    private async Task<IReadOnlyList<CharacterProfile>> UpdateRegisterAsync(
        string slotName, int pageIndex,
        Func<IReadOnlyList<CharacterProfile>, IReadOnlyList<CharacterProfile>> change,
        Func<SceneState, SceneState>? sceneChange,
        CancellationToken ct)
    {
        var register = change(await GetPageCharactersAsync(slotName, pageIndex, ct));
        await _storyRepository.SavePageCharactersAsync(slotName, pageIndex, JsonSerializer.Serialize(register), ct);

        if (sceneChange is not null && await GetPageSceneAsync(slotName, pageIndex, ct) is { } scene)
            await _storyRepository.SavePageSceneAsync(slotName, pageIndex, JsonSerializer.Serialize(sceneChange(scene)), ct);

        return register;
    }

    /// <summary>
    /// Reads the character roster stored for a page.
    /// </summary>
    public async Task<IReadOnlyList<CharacterProfile>> GetPageCharactersAsync(
        string slotName, int pageIndex, CancellationToken ct = default)
    {
        var json = await _storyRepository.GetPageCharactersAsync(slotName, pageIndex, ct);
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<CharacterProfile>();

        try
        {
            return JsonSerializer.Deserialize<List<CharacterProfile>>(json) ?? (IReadOnlyList<CharacterProfile>)Array.Empty<CharacterProfile>();
        }
        catch (JsonException)
        {
            return Array.Empty<CharacterProfile>();
        }
    }

    /// <summary>
    /// Reads the secrets stored for a page (both revealed and hidden; the UI shows only revealed).
    /// </summary>
    /// <inheritdoc />
    public async Task<IReadOnlyList<PageCorrection>> GetPageCorrectionsAsync(string slotName, int pageIndex, CancellationToken ct = default)
    {
        var json = await _storyRepository.GetPageCorrectionsAsync(slotName, pageIndex, ct);
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<PageCorrection>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<(string Text, IReadOnlyList<PageCorrection> Corrections)?> UndoCorrectionAsync(
        string slotName, int pageIndex, int correction, CancellationToken ct = default)
    {
        var corrections = (await GetPageCorrectionsAsync(slotName, pageIndex, ct)).ToList();
        if (correction < 0 || correction >= corrections.Count || corrections[correction].Undone)
            return null;
        if (await LoadPageAsync(slotName, pageIndex, ct) is not Result<PageInfo>.Success page)
            return null;
        if (PageCorrector.Undo(page.Value.NarrativeText, corrections[correction]) is not { } text)
            return null;

        corrections[correction] = corrections[correction] with { Undone = true };
        await _storyRepository.UpdatePageTextAsync(slotName, pageIndex, text, ct);
        await _storyRepository.SavePageCorrectionsAsync(slotName, pageIndex, JsonSerializer.Serialize(corrections), ct);
        return (text, corrections);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StorySecret>> UpdatePageSecretsAsync(
        string slotName, int pageIndex, IReadOnlyList<StorySecret> secrets, CancellationToken ct = default)
    {
        var cleaned = StorySecrets.Clean(secrets);
        await _storyRepository.SavePageSecretsAsync(slotName, pageIndex, JsonSerializer.Serialize(cleaned), ct);
        return cleaned;
    }

    public async Task<IReadOnlyList<StorySecret>> GetPageSecretsAsync(
        string slotName, int pageIndex, CancellationToken ct = default)
    {
        var json = await _storyRepository.GetPageSecretsAsync(slotName, pageIndex, ct);
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<StorySecret>();

        try
        {
            return JsonSerializer.Deserialize<List<StorySecret>>(json) ?? (IReadOnlyList<StorySecret>)Array.Empty<StorySecret>();
        }
        catch (JsonException)
        {
            return Array.Empty<StorySecret>();
        }
    }

    /// <summary>
    /// Reads the generated image URL for a page, or null if none.
    /// </summary>
    public async Task<string?> GetPageImageAsync(string slotName, int pageIndex, CancellationToken ct = default)
        => await _storyRepository.GetPageImageAsync(slotName, pageIndex, ct);

    /// <summary>
    /// Loads a specific page from database.
    /// </summary>
    public async Task<Result<PageInfo>> LoadPageAsync(
        string slotName,
        int pageIndex,
        CancellationToken ct = default)
    {
        var result = await _storyRepository.LoadPageAsync(slotName, pageIndex, ct);

        return result.Match<Result<PageInfo>>(
            onSuccess: page => Result<PageInfo>.Ok(new PageInfo(
                page.PageIndex,
                page.NarrativeText,
                page.GeneratedAt,
                page.ModelUsed,
                page.IntentDescription,
                page.AuthorDirective)),
            onFailure: error => Result<PageInfo>.Fail(error));
    }

    /// <summary>
    /// Gets timeline summary (all page indices).
    /// </summary>
    public async Task<List<int>> GetPageHistoryAsync(
        string slotName,
        CancellationToken ct = default)
    {
        return await _storyRepository.GetPageHistoryAsync(slotName, ct);
    }

    public async Task<IReadOnlyDictionary<int, string?>> GetPageModelsAsync(
        string slotName,
        CancellationToken ct = default)
    {
        return await _storyRepository.GetPageModelsAsync(slotName, ct);
    }

    /// <summary>
    /// Gets the display name for a story slot (falls back to slot name).
    /// </summary>
    public async Task<string> GetDisplayNameAsync(
        string slotName,
        CancellationToken ct = default)
    {
        return await _storyRepository.GetDisplayNameAsync(slotName, ct);
    }
}

/// <summary>
/// Simple DTO for page information.
/// </summary>
/// <summary>A freshly started run: the new slot, and the opening action to replay in it.</summary>
public record StoryRun(string SlotName, string? OpeningIntent);

public record PageInfo(
    int PageIndex,
    string NarrativeText,
    DateTime GeneratedAt,
    string ModelUsed = "",
    string IntentDescription = "",
    string? AuthorDirective = null);
