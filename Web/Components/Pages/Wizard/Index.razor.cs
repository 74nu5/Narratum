namespace Narratum.Web.Components.Pages.Wizard;

using Narratum.Core;
using Narratum.Llm.Azure;
using Narratum.Web.Models;
using Narratum.Web.Services;

public partial class Index
{
    // Places come before characters, so a character's « Où le trouver » can offer them.
    private readonly string[] stepTitles = ["Monde", "Genre", "Lieux", "Personnages", "Départ", "Résumé"];
    private int currentStep;

    // Genre catalogue (code → French label).
    private static readonly IReadOnlyList<KeyValuePair<string, string>> genreOptions =
    [
        new("Fantasy", "Fantasy"),
        new("SciFi", "Science-Fiction"),
        new("Mystery", "Mystère"),
        new("Horror", "Horreur"),
        new("Historical", "Historique"),
    ];

    private string worldName = string.Empty;
    private string worldDescription = string.Empty;
    private string genre = "Fantasy";
    private string narrativeStyle = string.Empty;
    private string narratorRules = string.Empty;
    private string prologue = string.Empty;
    private string objective = string.Empty;

    // Optional opening action: when filled, the first page is generated right after creation.
    private string firstAction = string.Empty;
    private string model = ModelSelectionService.AvailableModels[0].Id;
    private IReadOnlyList<ModelOption> models = ModelSelectionService.AvailableModels;
    private IReadOnlyList<ModelOption> localModels = [];
    private IReadOnlyList<AzureSubscriptionInfo> subscriptions = [];
    private string? currentSubscription;
    private readonly List<CharacterDraft> characters = [];
    private readonly List<LocationInput> locations = [];
    private readonly CharacterSheetListsDraft sheetLists = new();
    private readonly SceneSettingsDraft sceneDraft = new();
    private string narrationPerson = Narration.ThirdPerson;
    private string played = string.Empty;

    private IReadOnlyList<CharacterDraft> PlayableCharacters => this.NamedCharacters.Where(c => c.Playable).ToList();

    private IReadOnlyList<CharacterDraft> NamedCharacters =>
        this.characters.Where(c => c.IsNamed).ToList();

    private IReadOnlyList<string> PlaceNames =>
        [.. this.NamedLocations.Select(l => l.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    private IReadOnlyList<LocationInput> NamedLocations =>
        this.locations.Where(l => !string.IsNullOrWhiteSpace(l.Name)).ToList();

    // Inline dot style for a wizard step marker (current / done / upcoming).
    private static string StepDotStyle(bool current, bool done) => current
        ? "background:var(--accent);color:var(--on-accent);box-shadow:0 0 0 4px var(--accent-glow)"
        : done ? "background:transparent;color:var(--accent);border:1px solid var(--accent)"
        : "background:transparent;color:var(--text-3);border:1px solid var(--border-strong)";

    protected override async Task OnInitializedAsync()
    {
        this.localModels = await this.ModelCatalog.GetModelsAsync(this.LlmClient);
        this.subscriptions = await this.AzureState.GetSubscriptionsAsync();
        this.currentSubscription = this.AzureState.CurrentSubscriptionId;
        if (await this.Profiles.GetSubscriptionChoiceAsync() is { } saved
            && (saved == AzureFoundryState.LocalOnly || this.subscriptions.Any(s => s.SubscriptionId == saved)))
        {
            this.AzureState.SetCurrentSubscription(saved);
            this.currentSubscription = saved;
        }
        await this.RebuildModelListAsync();

        // The writer used last is the default here too (decision D4).
        var lastUsed = await this.Profiles.GetLastWriterModelAsync();
        this.model = !string.IsNullOrWhiteSpace(lastUsed) && this.models.Any(m => m.Id == lastUsed)
            ? lastUsed
            : this.models.FirstOrDefault(m => this.LmStudio.Find(m.Id)?.IsLoaded == true)?.Id
              ?? this.models.FirstOrDefault()?.Id
              ?? this.model;
    }

    // LM Studio first (decision D1), then Foundry Local, then the current Azure subscription.
    private async Task RebuildModelListAsync()
    {
        var lmStudioModels = await this.LmStudio.GetModelOptionsAsync();
        var azureModels = await this.AzureState.GetAzureModelsAsync();
        this.models = [.. lmStudioModels, .. this.localModels, .. azureModels];
    }

    private async Task OnSubscriptionChanged()
    {
        if (string.IsNullOrEmpty(this.currentSubscription))
            return;

        this.AzureState.SetCurrentSubscription(this.currentSubscription);
        await this.Profiles.SetSubscriptionChoiceAsync(this.currentSubscription);
        await this.RebuildModelListAsync();
        if (this.models.All(m => m.Id != this.model))
            this.model = this.models.FirstOrDefault()?.Id ?? this.model;
    }

    private bool CanProceed => this.currentStep switch
    {
        0 => !string.IsNullOrWhiteSpace(this.worldName),
        _ => true,
    };

    // No minimum cast (decision Q2): a universe may have no character at all.
    private bool CanCreate => !string.IsNullOrWhiteSpace(this.worldName);

    private void NextStep()
    {
        if (this.currentStep < this.stepTitles.Length - 1)
            this.currentStep++;
    }

    private void PreviousStep()
    {
        if (this.currentStep > 0)
            this.currentStep--;
    }

    /// <summary>
    /// The wizard now defines a <em>universe</em>, then starts its first run. Everything collected
    /// here is the reusable setting; the run is just the first playthrough of it.
    /// </summary>
    private async Task CreateStory()
    {
        var universe = await this.Universes.CreateAsync(
            this.worldName,
            this.genre,
            string.IsNullOrWhiteSpace(this.worldDescription) ? null : this.worldDescription,
            string.IsNullOrWhiteSpace(this.narrativeStyle) ? null : this.narrativeStyle,
            [.. this.NamedCharacters.Select(c => c.ToCharacter(this.sheetLists.PersonalityTraits, this.sheetLists.AppearanceFields))],
            [.. this.NamedLocations.Select(l => new WorldPlace(l.Name.Trim(), l.Description))],
            string.IsNullOrWhiteSpace(this.firstAction) ? null : this.firstAction.Trim(),
            this.model,
            Blank(this.prologue),
            Blank(this.objective),
            Blank(this.narratorRules),
            this.sheetLists.AppearanceFields,
            this.sheetLists.PersonalityTraits,
            this.sceneDraft.ToSettings(),
            this.narrationPerson);

        // The generation screen opens on the last writer used: make it the one chosen here.
        await this.Profiles.SetLastWriterModelAsync(this.model);

        // The run is played as the chosen character, if it is still playable (lot 4).
        var playedName = this.PlayableCharacters.Any(c => c.Name.Trim() == this.played) ? this.played : null;
        var run = await this.GenService.StartRunAsync(universe.UniverseId, playedName);
        if (run is not Result<StoryRun>.Success success)
            return;

        // Hand the opening action over so the generation screen writes page 1 straight away.
        var target = string.IsNullOrWhiteSpace(success.Value.OpeningIntent)
            ? $"/generation/{success.Value.SlotName}"
            : $"/generation/{success.Value.SlotName}?intent={Uri.EscapeDataString(success.Value.OpeningIntent)}";

        this.Navigation.NavigateTo(target);
    }

    private static string? Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Location row captured by the wizard form.</summary>
    public sealed class LocationInput
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }
}
