namespace Narratum.Web.Services;

using System.Text.Json;

using Narratum.Core;
using Narratum.Web.Models;

/// <summary>
/// Universes as the Web layer sees them: typed cast and places rather than JSON blobs.
/// A universe is the reusable setting; each story is one run of it.
/// </summary>
public sealed class UniverseService
{
    private readonly IUniverseRepository _repository;
    private readonly ILogger<UniverseService> _logger;

    public UniverseService(IUniverseRepository repository, ILogger<UniverseService> logger)
    {
        this._repository = repository;
        this._logger = logger;
    }

    public async Task<IReadOnlyList<UniverseInfo>> ListAsync(CancellationToken ct = default)
        => [.. (await this._repository.ListAsync(ct)).Select(ToInfo)];

    public async Task<UniverseInfo?> GetAsync(string universeId, CancellationToken ct = default)
    {
        var universe = await this._repository.GetAsync(universeId, ct);
        return universe is null ? null : ToInfo(universe);
    }

    /// <summary>Creates a universe from what the wizard collected.</summary>
    public async Task<UniverseInfo> CreateAsync(
        string name,
        string genreStyle,
        string? description,
        string? narrativeStyle,
        IReadOnlyList<WorldCharacter> characters,
        IReadOnlyList<WorldPlace> locations,
        string? openingAction,
        string? defaultModel,
        string? prologue = null,
        string? objective = null,
        string? narratorRules = null,
        IReadOnlyList<string>? appearanceFields = null,
        IReadOnlyList<string>? personalityTraits = null,
        SceneSettings? scene = null,
        string? narrationPerson = null,
        CancellationToken ct = default)
    {
        var universe = new Universe(
            $"univers-{DateTime.UtcNow:yyyyMMdd-HHmmss}",
            name,
            genreStyle,
            description,
            narrativeStyle,
            JsonSerializer.Serialize(characters),
            JsonSerializer.Serialize(locations),
            openingAction,
            defaultModel,
            DateTime.UtcNow,
            prologue,
            objective,
            narratorRules,
            SerializeList(appearanceFields),
            SerializeList(personalityTraits),
            scene is null ? null : JsonSerializer.Serialize(scene),
            narrationPerson is null ? null : Narration.Normalize(narrationPerson));

        var created = await this._repository.CreateAsync(universe, ct);
        this._logger.LogInformation("Created universe {UniverseId} ({Name})", created.UniverseId, created.Name);

        return ToInfo(created);
    }

    public Task UpdateAsync(UniverseInfo universe, CancellationToken ct = default)
        => this._repository.UpdateAsync(new Universe(
            universe.UniverseId,
            universe.Name,
            universe.GenreStyle,
            universe.Description,
            universe.NarrativeStyle,
            JsonSerializer.Serialize(universe.Characters),
            JsonSerializer.Serialize(universe.Locations),
            universe.OpeningAction,
            universe.DefaultModel,
            universe.CreatedAt,
            universe.Prologue,
            universe.Objective,
            universe.NarratorRules,
            SerializeList(universe.AppearanceFields),
            SerializeList(universe.PersonalityTraits),
            universe.Scene is null ? null : JsonSerializer.Serialize(universe.Scene),
            universe.NarrationPerson is null ? null : Narration.Normalize(universe.NarrationPerson),
            universe.Dynamics?.Serialize()), ct);

    public Task DeleteAsync(string universeId, CancellationToken ct = default)
        => this._repository.DeleteAsync(universeId, ct);

    /// <summary>
    /// Promotes a character a run invented into the universe's cast, so the <em>next</em> runs
    /// start with it. Runs in progress are untouched — they already carry it in their own page
    /// roster, and their snapshot is deliberately frozen. Matching on the name keeps this
    /// idempotent: adding the same character twice is a no-op rather than a duplicate.
    /// </summary>
    public async Task<bool> AddCharacterAsync(
        string universeId, WorldCharacter character, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(character.Name))
            return false;

        var universe = await this.GetAsync(universeId, ct);
        if (universe is null)
            return false;

        if (universe.Characters.Any(c => string.Equals(c.Name, character.Name, StringComparison.OrdinalIgnoreCase)))
            return false;

        await this.UpdateAsync(universe with { Characters = [.. universe.Characters, character] }, ct);

        this._logger.LogInformation(
            "Promoted character {Character} into universe {UniverseId}", character.Name, universeId);

        return true;
    }

    private static UniverseInfo ToInfo(Universe u) => new(
        u.UniverseId,
        u.Name,
        u.GenreStyle,
        u.Description,
        u.NarrativeStyle,
        Deserialize<WorldCharacter>(u.SerializedCharacters),
        Deserialize<WorldPlace>(u.SerializedLocations),
        u.OpeningAction,
        u.DefaultModel,
        u.CreatedAt,
        u.Prologue,
        u.Objective,
        u.NarratorRules,
        NullIfEmpty(Deserialize<string>(u.SerializedAppearanceFields)),
        NullIfEmpty(Deserialize<string>(u.SerializedPersonalityTraits)),
        SceneSettingsOf(u.SerializedSceneSettings),
        u.NarrationPerson,
        StoryDynamics.Read(u.SerializedDynamics));

    /// <summary>A universe's time settings; null when it has none or they no longer read.</summary>
    public static SceneSettings? SceneSettingsOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<SceneSettings>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // An absent list stays null: the universe then uses the default list (universes before lot 2).
    private static string? SerializeList(IReadOnlyList<string>? list)
        => list is { Count: > 0 } ? JsonSerializer.Serialize(list) : null;

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> list) => list.Count > 0 ? list : null;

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
}
