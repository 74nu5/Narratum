namespace Narratum.Web.Models;

using Narratum.Web.Services.Prompting;

/// <summary>
/// Données collectées par le Wizard pour créer une nouvelle histoire.
/// </summary>
public record StoryCreationRequest(
    string WorldName,
    string GenreStyle,
    List<(string Name, string? Description)> Characters,
    string? WorldDescription = null,
    string? NarrativeStyle = null,
    List<(string Name, string? Description)>? Locations = null,
    string? Model = null,
    string? Prologue = null,
    string? Objective = null,
    string? NarratorRules = null,
    IReadOnlyList<WorldCharacter>? Cast = null,
    IReadOnlyList<string>? AppearanceFields = null,
    IReadOnlyList<string>? PersonalityTraits = null,
    SceneSettings? Scene = null,
    string? NarrationPerson = null,
    string? PlayedCharacter = null,
    StoryDynamics? Dynamics = null)
{
    /// <summary>
    /// Les fiches complètes quand elles sont connues (une partie d'univers), sinon celles tirées de
    /// <see cref="Characters"/>, qui ne portent qu'un nom et une description.
    /// </summary>
    public IReadOnlyList<WorldCharacter> Sheets
        => this.Cast ?? [.. this.Characters.Select(c => new WorldCharacter(c.Name, c.Description))];
}

/// <summary>
/// La « bible » de l'univers : tout ce que l'auteur a défini à la création et qui ne change
/// plus ensuite. Persistée avec l'histoire et réinjectée dans les prompts, pour que le monde,
/// les lieux, les personnages et le ton pèsent réellement sur chaque page.
/// </summary>
public record StoryWorld(
    string WorldName,
    string GenreStyle,
    string? WorldDescription = null,
    string? NarrativeStyle = null,
    IReadOnlyList<WorldCharacter>? Characters = null,
    IReadOnlyList<WorldPlace>? Locations = null,
    string? Prologue = null,
    string? Objective = null,
    string? NarratorRules = null,
    IReadOnlyList<string>? AppearanceFields = null,
    IReadOnlyList<string>? PersonalityTraits = null,
    SceneSettings? Scene = null,
    string? NarrationPerson = null,
    string? PlayedCharacter = null,
    StoryDynamics? Dynamics = null)
{
    /// <summary>Rendu lisible pour un prompt : rien n'est émis quand la bible est vide.</summary>
    /// <remarks>
    /// The wording is in <c>Prompts/commun/bible.prompty</c>. The played character and the person
    /// of the story (lot 4) are in the bible, so every agent knows who « je » or « tu » is. The
    /// characters' stable part (names, summary, description, where to find them) is here; their
    /// state in the scene comes at the end of the narrator's prompt, page by page (lot 5).
    /// </remarks>
    public string ToPromptSection()
        => PromptTemplates.Text("commun/bible", new()
        {
            ["monde"] = this.WorldName,
            ["genre"] = Genres.Label(this.GenreStyle).ToLowerInvariant(),
            ["description"] = PromptTemplates.Blank(this.WorldDescription),
            ["style"] = PromptTemplates.Blank(this.NarrativeStyle),
            ["pointDeVue"] = Narration.PointOfView(this.PlayedCharacter, this.NarrationPerson) ?? string.Empty,
            ["regles"] = PromptTemplates.Trimmed(this.NarratorRules),
            ["objectif"] = PromptTemplates.Trimmed(this.Objective),
            ["prologue"] = PromptTemplates.Trimmed(this.Prologue),
            ["personnages"] = PromptTemplates.List(
                (this.Characters ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)),
                c => new Dictionary<string, object?>
                {
                    ["nom"] = c.Name,
                    ["alias"] = PromptTemplates.List(c.Aliases, a => a),
                    ["portrait"] = c.Portrait(),
                    ["lieu"] = PromptTemplates.Trimmed(c.Place),
                    ["precision"] = PromptTemplates.Trimmed(c.PlaceDetail),
                }),
            ["lieux"] = PromptTemplates.List(
                (this.Locations ?? []).Where(l => !string.IsNullOrWhiteSpace(l.Name)),
                l => new Dictionary<string, object?>
                {
                    ["nom"] = l.Name,
                    ["description"] = PromptTemplates.Blank(l.Description),
                }),
            ["compteurs"] = PromptTemplates.List(
                this.Dynamics?.NamedCounters,
                c => new Dictionary<string, object?>
                {
                    ["nom"] = c.Name,
                    ["regle"] = PromptTemplates.Trimmed(c.Rule),
                    ["baisse"] = !c.OnlyUp,
                }),
        });

    /// <summary>The bible as discrete statements, for the consistency agent's fact list.</summary>
    public IEnumerable<string> ToFacts()
    {
        if (!string.IsNullOrWhiteSpace(this.WorldDescription))
            yield return $"Univers : {this.WorldDescription}";

        if (!string.IsNullOrWhiteSpace(this.NarratorRules))
            yield return $"Règles du monde : {this.NarratorRules}";

        foreach (var c in this.Characters ?? [])
        {
            if (c.Portrait() is { Length: > 0 } portrait)
                yield return $"{c.Name} : {portrait}";
        }

        foreach (var l in (this.Locations ?? []).Where(l => !string.IsNullOrWhiteSpace(l.Description)))
            yield return $"{l.Name} : {l.Description}";
    }
}

/// <summary>
/// Un univers réutilisable vu par l'UI : le décor, le ton, le casting, les lieux et la situation
/// de départ. Chaque histoire en est une partie.
/// </summary>
public record UniverseInfo(
    string UniverseId,
    string Name,
    string GenreStyle,
    string? Description,
    string? NarrativeStyle,
    IReadOnlyList<WorldCharacter> Characters,
    IReadOnlyList<WorldPlace> Locations,
    string? OpeningAction,
    string? DefaultModel,
    DateTime CreatedAt,
    string? Prologue = null,
    string? Objective = null,
    string? NarratorRules = null,
    IReadOnlyList<string>? AppearanceFields = null,
    IReadOnlyList<string>? PersonalityTraits = null,
    SceneSettings? Scene = null,
    string? NarrationPerson = null,
    StoryDynamics? Dynamics = null)
{
    /// <summary>La bible telle qu'elle est injectée dans les prompts.</summary>
    public StoryWorld ToWorld()
        => new(
            this.Name, this.GenreStyle, this.Description, this.NarrativeStyle, this.Characters, this.Locations,
            this.Prologue, this.Objective, this.NarratorRules, this.AppearanceFields, this.PersonalityTraits, this.Scene,
            this.NarrationPerson, Dynamics: this.Dynamics);

    /// <summary>The characters a run may be played as.</summary>
    public IReadOnlyList<WorldCharacter> Playable => [.. this.Characters.Where(c => c.Playable && !string.IsNullOrWhiteSpace(c.Name))];
}

/// <summary>
/// La fiche fixe d'un personnage de l'univers (lot 2 ; décisions Q3 à Q10). Les champs ajoutés
/// au lot 2 sont facultatifs : une fiche plus ancienne (nom + description) se relit telle quelle.
/// </summary>
/// <param name="Name">Le nom canonique.</param>
/// <param name="Description">Rôle, histoire, caractère : le détail.</param>
/// <param name="Playable">Une partie peut être jouée en l'incarnant.</param>
/// <param name="Aliases">Les autres noms : surnoms, titres, descripteurs.</param>
/// <param name="Summary">Une ou deux phrases, toujours données au narrateur.</param>
/// <param name="Place">Le lieu de l'univers où on le trouve.</param>
/// <param name="PlaceDetail">Une précision libre sur ce lieu (« la nuit, sur les toits »).</param>
/// <param name="Secret">Ce que le narrateur sait et le joueur non.</param>
/// <param name="Personality">La personnalité de départ : trait → score de 0 à 100.</param>
/// <param name="Appearance">L'apparence de départ : champ → texte.</param>
/// <param name="SecretPolicy">Jusqu'où le narrateur peut aller avec le secret (P3).</param>
public record WorldCharacter(
    string Name,
    string? Description = null,
    bool Playable = false,
    IReadOnlyList<string>? Aliases = null,
    string? Summary = null,
    string? Place = null,
    string? PlaceDetail = null,
    string? Secret = null,
    IReadOnlyDictionary<string, int>? Personality = null,
    IReadOnlyDictionary<string, string>? Appearance = null,
    Narratum.Orchestration.Models.SecretPolicy SecretPolicy = Narratum.Orchestration.Models.SecretPolicy.ParIndices)
{
    /// <summary>Le résumé puis la description, pour la bible : « Apprentie. Myope, gants de laine. ».</summary>
    public string Portrait()
    {
        var summary = this.Summary?.Trim() ?? string.Empty;
        var description = this.Description?.Trim() ?? string.Empty;
        if (summary.Length == 0)
            return description;
        if (description.Length == 0)
            return summary;
        return summary.EndsWith('.') || summary.EndsWith('!') || summary.EndsWith('?') || summary.EndsWith('…')
            ? $"{summary} {description}"
            : $"{summary}. {description}";
    }
}

/// <summary>Un lieu tel que défini à la création (nom + description libre).</summary>
public record WorldPlace(string Name, string? Description = null);

/// <summary>
/// Métadonnées d'une histoire pour la liste/bibliothèque.
/// </summary>
public record StoryEntry
{
    public required string SlotName { get; init; }
    public required string DisplayName { get; init; }
    public required DateTime LastModified { get; init; }
    public required int PageCount { get; init; }
    public required string GenreStyle { get; init; }
    public string? Description { get; init; }
    public int TotalWordCount { get; init; }

    /// <summary>The universe this story is a run of, or null for an unattached legacy story.</summary>
    public string? UniverseId { get; init; }
}

/// <summary>
/// État complet d'une page d'histoire pour l'UI.
/// </summary>
public record PageState
{
    public required int PageIndex { get; init; }
    public required string NarrativeText { get; init; }
    public required DateTime GeneratedAt { get; init; }
    public string? IntentDescription { get; init; }
    public string? ModelUsed { get; init; }
    public bool CanRegenerate => PageIndex > 0; // Pas de régénération pour page 0
}
