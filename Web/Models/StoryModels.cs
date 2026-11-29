namespace Narratum.Web.Models;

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
    string? PlayedCharacter = null)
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
    string? PlayedCharacter = null)
{
    /// <summary>Rendu lisible pour un prompt : rien n'est émis quand la bible est vide.</summary>
    public string ToPromptSection()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("Monde : ").Append(this.WorldName);

        if (!string.IsNullOrWhiteSpace(this.GenreStyle))
            sb.Append(" (").Append(this.GenreStyle).Append(')');

        if (!string.IsNullOrWhiteSpace(this.WorldDescription))
            sb.Append('\n').Append(this.WorldDescription);

        if (!string.IsNullOrWhiteSpace(this.NarrativeStyle))
            sb.Append("\nStyle narratif à tenir : ").Append(this.NarrativeStyle);

        // The played character and the person of the story (lot 4): in the bible, so every agent knows
        // who « je » or « tu » is.
        if (Narration.PointOfView(this.PlayedCharacter, this.NarrationPerson) is { } pointOfView)
            sb.Append('\n').Append(pointOfView);

        if (!string.IsNullOrWhiteSpace(this.NarratorRules))
            sb.Append("\nRègles du monde et consignes, à respecter impérativement :\n").Append(this.NarratorRules.Trim());

        if (!string.IsNullOrWhiteSpace(this.Objective))
            sb.Append("\nObjectif de l'histoire (le récit y tend, sans l'atteindre trop vite) : ").Append(this.Objective.Trim());

        if (!string.IsNullOrWhiteSpace(this.Prologue))
            sb.Append("\nPrologue (ce qui précède la page 1, déjà connu du lecteur) :\n").Append(this.Prologue.Trim());

        var characters = (this.Characters ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
        if (characters.Count > 0)
        {
            // Name, other names, summary, description and where to find them: the stable part. The state
            // of the characters in the scene (appearance, personality, secret) comes at the end of the
            // narrator's prompt, page by page (lot 5).
            sb.Append("\nPersonnages :");
            foreach (var c in characters)
            {
                sb.Append("\n- ").Append(c.Name);
                if (c.Aliases is { Count: > 0 } aliases)
                    sb.Append(" (aussi appelé : ").Append(string.Join(", ", aliases)).Append(')');
                if (c.Portrait() is { Length: > 0 } portrait)
                    sb.Append(" — ").Append(portrait);
                if (!string.IsNullOrWhiteSpace(c.Place))
                    sb.Append(" (se trouve : ").Append(c.Place.Trim())
                      .Append(string.IsNullOrWhiteSpace(c.PlaceDetail) ? string.Empty : $", {c.PlaceDetail.Trim()}").Append(')');
            }
        }

        var places = (this.Locations ?? []).Where(l => !string.IsNullOrWhiteSpace(l.Name)).ToList();
        if (places.Count > 0)
        {
            sb.Append("\nLieux :");
            foreach (var l in places)
                sb.Append("\n- ").Append(l.Name)
                  .Append(string.IsNullOrWhiteSpace(l.Description) ? string.Empty : $" — {l.Description}");
        }

        return sb.ToString();
    }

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
    string? NarrationPerson = null)
{
    /// <summary>La bible telle qu'elle est injectée dans les prompts.</summary>
    public StoryWorld ToWorld()
        => new(
            this.Name, this.GenreStyle, this.Description, this.NarrativeStyle, this.Characters, this.Locations,
            this.Prologue, this.Objective, this.NarratorRules, this.AppearanceFields, this.PersonalityTraits, this.Scene,
            this.NarrationPerson);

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
    IReadOnlyDictionary<string, string>? Appearance = null)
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
