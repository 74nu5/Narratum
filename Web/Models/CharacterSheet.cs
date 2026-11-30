namespace Narratum.Web.Models;

/// <summary>
/// The lists that shape a universe's character sheets: the appearance fields and the personality
/// traits (decisions Q7 and Q8: one list per universe, the author's own lists by default).
/// </summary>
public static class CharacterSheet
{
    /// <summary>The default appearance fields, as the author listed them on 29/11/2026.</summary>
    public static readonly IReadOnlyList<string> DefaultAppearanceFields =
    [
        "haut", "bas", "sous-vêtements", "chaussures", "cheveux", "maquillage",
        "accessoires", "bijoux", "tatouages", "piercings", "style", "présentation",
    ];

    /// <summary>The default personality traits, scored 0 to 100, as the author listed them on 29/11/2026.</summary>
    public static readonly IReadOnlyList<string> DefaultPersonalityTraits =
    [
        "pureté", "innocence", "pudeur", "chasteté", "vertu", "objet", "domination", "soumise",
        "compassion", "loyauté", "corruption", "luxure", "tentation", "perversité", "orgueil",
        "égoïsme", "rébellion", "volonté",
    ];

    /// <summary>The lowest and highest score of a trait.</summary>
    public const int MinScore = 0;

    /// <inheritdoc cref="MinScore"/>
    public const int MaxScore = 100;

    /// <summary>A universe's list, or the default one when it has none (universes made before lot 2).</summary>
    public static IReadOnlyList<string> OrDefault(IReadOnlyList<string>? list, IReadOnlyList<string> defaults)
        => list is { Count: > 0 } ? list : defaults;

    /// <summary>« haut, bas » or one item per line → the items, trimmed, without blanks or repeats.</summary>
    public static IReadOnlyList<string> ParseList(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : [.. text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The list as it is edited: « haut, bas, chaussures ».</summary>
    public static string FormatList(IEnumerable<string>? list) => string.Join(", ", list ?? []);
}

/// <summary>A universe's two lists while they are edited, as text.</summary>
public sealed class CharacterSheetListsDraft
{
    /// <summary>Gets or sets the appearance fields, comma-separated.</summary>
    public string AppearanceText { get; set; } = CharacterSheet.FormatList(CharacterSheet.DefaultAppearanceFields);

    /// <summary>Gets or sets the personality traits, comma-separated.</summary>
    public string TraitsText { get; set; } = CharacterSheet.FormatList(CharacterSheet.DefaultPersonalityTraits);

    /// <summary>Gets the appearance fields, or the defaults when the text is empty.</summary>
    public IReadOnlyList<string> AppearanceFields
        => CharacterSheet.OrDefault(CharacterSheet.ParseList(this.AppearanceText), CharacterSheet.DefaultAppearanceFields);

    /// <summary>Gets the personality traits, or the defaults when the text is empty.</summary>
    public IReadOnlyList<string> PersonalityTraits
        => CharacterSheet.OrDefault(CharacterSheet.ParseList(this.TraitsText), CharacterSheet.DefaultPersonalityTraits);

    /// <summary>The draft of a universe's lists (the defaults for a universe that has none).</summary>
    public static CharacterSheetListsDraft From(IReadOnlyList<string>? appearanceFields, IReadOnlyList<string>? traits) => new()
    {
        AppearanceText = CharacterSheet.FormatList(CharacterSheet.OrDefault(appearanceFields, CharacterSheet.DefaultAppearanceFields)),
        TraitsText = CharacterSheet.FormatList(CharacterSheet.OrDefault(traits, CharacterSheet.DefaultPersonalityTraits)),
    };
}

/// <summary>
/// A character's sheet while it is edited in the wizard or the universe editor: plain text fields
/// the form binds to, turned into a <see cref="WorldCharacter"/> on save.
/// </summary>
public sealed class CharacterDraft
{
    /// <summary>Gets or sets the canonical name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a run can be played as this character.</summary>
    public bool Playable { get; set; }

    /// <summary>Gets or sets the other names, comma-separated.</summary>
    public string Aliases { get; set; } = string.Empty;

    /// <summary>Gets or sets the short summary, always given to the narrator.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Gets or sets the description: role, history, character.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets the universe place where the character is found (empty for none).</summary>
    public string Place { get; set; } = string.Empty;

    /// <summary>Gets or sets a free precision on the place (« la nuit, sur les toits »).</summary>
    public string PlaceDetail { get; set; } = string.Empty;

    /// <summary>Gets or sets what only the narrator knows.</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>Gets or sets how far the narrator may go with the secret.</summary>
    public Narratum.Orchestration.Models.SecretPolicy SecretPolicy { get; set; }

    /// <summary>Gets the starting personality as typed, trait → score text (empty: to be inferred).</summary>
    public Dictionary<string, string> Personality { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the starting appearance, field → text (empty: to be inferred).</summary>
    public Dictionary<string, string> Appearance { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets a value indicating whether the sheet has a name (an unnamed row is not saved).</summary>
    public bool IsNamed => !string.IsNullOrWhiteSpace(this.Name);

    /// <summary>Gets how many traits have a starting score.</summary>
    public int ScoredTraits => this.Personality.Values.Count(v => ParseScore(v) is not null);

    /// <summary>Gets how many appearance fields are filled.</summary>
    public int FilledAppearance => this.Appearance.Values.Count(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>Makes sure every trait and field of the universe's lists can be bound.</summary>
    public void EnsureKeys(IReadOnlyList<string> traits, IReadOnlyList<string> appearanceFields)
    {
        foreach (var trait in traits)
            this.Personality.TryAdd(trait, string.Empty);
        foreach (var field in appearanceFields)
            this.Appearance.TryAdd(field, string.Empty);
    }

    /// <summary>The draft of a saved sheet.</summary>
    public static CharacterDraft From(WorldCharacter character)
    {
        var draft = new CharacterDraft
        {
            Name = character.Name,
            Playable = character.Playable,
            Aliases = CharacterSheet.FormatList(character.Aliases),
            Summary = character.Summary ?? string.Empty,
            Description = character.Description ?? string.Empty,
            Place = character.Place ?? string.Empty,
            PlaceDetail = character.PlaceDetail ?? string.Empty,
            Secret = character.Secret ?? string.Empty,
            SecretPolicy = character.SecretPolicy,
        };
        foreach (var (trait, score) in character.Personality ?? new Dictionary<string, int>())
            draft.Personality[trait] = score.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (field, value) in character.Appearance ?? new Dictionary<string, string>())
            draft.Appearance[field] = value;
        return draft;
    }

    /// <summary>
    /// The sheet to save. Only the traits and fields of the universe's current lists are kept; a
    /// score is clamped to 0–100; blank values are left out (the agent infers them later, Q10).
    /// </summary>
    public WorldCharacter ToCharacter(IReadOnlyList<string> traits, IReadOnlyList<string> appearanceFields)
    {
        var name = this.Name.Trim();
        var aliases = CharacterSheet.ParseList(this.Aliases)
            .Where(a => !string.Equals(a, name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var personality = new Dictionary<string, int>();
        foreach (var trait in traits)
        {
            if (this.Personality.TryGetValue(trait, out var text) && ParseScore(text) is { } score)
                personality[trait] = score;
        }

        var appearance = new Dictionary<string, string>();
        foreach (var field in appearanceFields)
        {
            if (this.Appearance.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value))
                appearance[field] = value.Trim();
        }

        return new WorldCharacter(
            name,
            Blank(this.Description),
            this.Playable,
            aliases.Count > 0 ? aliases : null,
            Blank(this.Summary),
            Blank(this.Place),
            Blank(this.PlaceDetail),
            Blank(this.Secret),
            personality.Count > 0 ? personality : null,
            appearance.Count > 0 ? appearance : null,
            this.SecretPolicy);
    }

    /// <summary>A typed score, clamped to 0–100; null when it is not a number.</summary>
    public static int? ParseScore(string? text)
        => int.TryParse(text?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var score)
            ? Math.Clamp(score, CharacterSheet.MinScore, CharacterSheet.MaxScore)
            : null;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
