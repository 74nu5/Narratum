namespace Narratum.Web.Services;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Narratum.Orchestration.Models;
using Narratum.Web.Models;

/// <summary>
/// The run's character register and scene, kept by code (lots 3 and 7; « le modèle propose, le code
/// décide et applique »). The scene and characters agent only proposes; here each proposal is
/// checked — the character is in the page, the trait or field belongs to the universe's lists, a
/// change cites a passage found word for word in the page, a personality shift stays within
/// <see cref="MaxTraitShift"/> points — and applied, dated and noted in the character's history,
/// or rejected with its reason.
/// </summary>
public static class CharacterRegister
{
    /// <summary>The most a trait may move in one page (decision Q9).</summary>
    public const int MaxTraitShift = 5;

    /// <summary>The most new facts a character gains in one page.</summary>
    public const int MaxNewFactsPerPage = 3;

    /// <summary>The changes a character's history keeps (the latest ones).</summary>
    public const int MaxHistory = 60;

    /// <summary>A proof shorter than this proves nothing (« elle »).</summary>
    public const int MinProofLength = 8;

    /// <summary>The longest place or appearance value kept.</summary>
    public const int MaxValueLength = 120;

    /// <summary>A run's starting register: the universe's sheets, not met yet (page 0).</summary>
    public static IReadOnlyList<CharacterProfile> Seed(IEnumerable<WorldCharacter>? sheets)
        => [.. (sheets ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(FromSheet)];

    /// <summary>
    /// The register to start a page from: the previous page's, with the universe's sheets it lacks
    /// (a run started before lot 3, whose roster came only from the agent) added or completed —
    /// never overwriting what the run has already recorded.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Reconcile(IReadOnlyList<CharacterProfile> previous, IEnumerable<WorldCharacter>? sheets)
    {
        var register = previous.ToList();
        foreach (var sheet in (sheets ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            var index = IndexOf(register, sheet.Name);
            if (index < 0)
            {
                register.Add(FromSheet(sheet));
                continue;
            }

            var entry = register[index];
            if (entry.FromUniverse)
                continue;

            register[index] = entry with
            {
                Aliases = MergeNames(entry.Aliases, sheet.Aliases),
                Summary = entry.Summary ?? sheet.Summary,
                Secret = entry.Secret ?? sheet.Secret,
                Playable = sheet.Playable,
                FromUniverse = true,
                Appearance = entry.Appearance ?? sheet.Appearance,
                Personality = entry.Personality ?? sheet.Personality,
            };
        }

        return register;
    }

    /// <summary>
    /// The characters the page shows: their name or another name appears in it, or they were
    /// present at the end of the previous page and in the agent's « present » list.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> InScene(IReadOnlyList<CharacterProfile> register, string pageText)
    {
        var text = Normalize(pageText);
        return [.. register.Where(c => Mentioned(c, text))];
    }

    /// <summary>The index of the sheet a name designates (its name or another name), or -1.</summary>
    public static int IndexOf(IReadOnlyList<CharacterProfile> register, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return -1;

        for (var i = 0; i < register.Count; i++)
        {
            var c = register[i];
            if (StoryCharacters.SameCharacter(c.Name, name)
                || (c.Aliases ?? []).Any(a => StoryCharacters.SameCharacter(a, name)))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>True when the passage is in the page, word for word once quotes, case and spacing are set aside.</summary>
    public static bool ProofHolds(string? proof, string pageText)
    {
        if (string.IsNullOrWhiteSpace(proof))
            return false;

        var text = Normalize(pageText);
        var fragments = Normalize(proof)
            .Split(["...", "…"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Trim(' ', ',', ';'))
            .Where(f => f.Length > 0)
            .ToList();

        return fragments.Count > 0
            && fragments.Sum(f => f.Length) >= MinProofLength
            && fragments.All(text.Contains);
    }

    /// <summary>
    /// Applies the agent's report to the register and the scene, and says what was applied and what
    /// was rejected. A missing report (the agent failed) still marks the characters the page names
    /// as met and keeps the clock where it was.
    /// </summary>
    public static RegisterOutcome Apply(RegisterInput input, SceneReport? report)
    {
        var register = input.Register.ToList();
        var applied = new List<string>();
        var rejected = new List<string>();
        var page = input.PageIndex;
        var text = input.PageText;
        var traits = input.PersonalityTraits;
        var fields = input.AppearanceFields;

        // 1. Newcomers first, so the scene and the updates can name them.
        foreach (var newcomer in report?.Newcomers ?? [])
        {
            if (string.IsNullOrWhiteSpace(newcomer.Name))
                continue;

            var name = Clip(newcomer.Name.Trim(), 80);
            if (IndexOf(register, name) is var known and >= 0)
            {
                // A known character under another name: their first appearance, not a new sheet.
                register[known] = FirstAppearance(register[known], newcomer.Appearance, newcomer.InitialTraits, input, applied, rejected);
                continue;
            }

            if (!ProofHolds(newcomer.Proof, text) && !Mentioned(name, Normalize(text)))
            {
                rejected.Add($"{name} · arrivée rejetée : ni le nom ni le passage cité ne sont dans la page");
                continue;
            }

            var entry = new CharacterProfile(
                name, Clip(newcomer.Role?.Trim() ?? string.Empty, 80), string.Empty, string.Empty, [],
                Summary: Blank(newcomer.Summary), Met: true,
                History: [new RegisterChange(page, "arrivée", name, null, Blank(newcomer.Summary), Proof: Blank(newcomer.Proof))]);
            register.Add(FirstAppearance(entry, newcomer.Appearance, newcomer.InitialTraits, input, applied, rejected));
            applied.Add($"{name} · nouveau personnage{(string.IsNullOrWhiteSpace(newcomer.Role) ? string.Empty : $" ({newcomer.Role.Trim()})")}");
        }

        // 2. Who is in the page: named in it, or listed present by the agent.
        var normalizedText = Normalize(text);
        var inScene = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in register.Where(c => Mentioned(c, normalizedText)))
            inScene.Add(c.Name);
        var present = new List<string>();
        foreach (var name in report?.Scene?.Present ?? [])
        {
            var index = IndexOf(register, name);
            if (index >= 0 && !present.Contains(register[index].Name))
                present.Add(register[index].Name);
        }

        if (report?.Scene is null)
            present.AddRange(inScene.Where(n => !present.Contains(n)));
        foreach (var name in present)
            inScene.Add(name);

        // 3. Updates, each checked.
        foreach (var update in report?.Updates ?? [])
        {
            var index = IndexOf(register, update.Name);
            if (index < 0)
            {
                if (!string.IsNullOrWhiteSpace(update.Name))
                    rejected.Add($"{update.Name} · rejeté : aucune fiche à ce nom");
                continue;
            }

            var entry = register[index];
            if (!inScene.Contains(entry.Name))
            {
                rejected.Add($"{entry.Name} · rejeté : absent de la page");
                continue;
            }

            if (!entry.Met)
                entry = FirstAppearance(entry, update.Appearance, update.InitialTraits, input, applied, rejected);
            else
                entry = ApplyInitialTraits(entry, update.InitialTraits, input, applied, rejected);

            entry = ApplyUpdate(entry, update, input, register, applied, rejected);
            register[index] = entry;
        }

        // 4. The scene: the clock moves by what the agent measured, the place follows.
        var before = input.SceneBefore;
        var elapsed = report?.Scene is { } s
            ? StoryClock.SnapToMoment(
                input.Settings, StoryClock.Advance(input.Settings, before.ElapsedMinutes, s.ElapsedAmount, s.ElapsedUnit), s.Moment)
            : before.ElapsedMinutes;
        var place = PlaceOf(report?.Scene?.Place, input.PlaceNames) ?? before.Place;
        var scene = new SceneState(elapsed, place, present);

        // 5. Everyone in the page is met, and where the scene is.
        for (var i = 0; i < register.Count; i++)
        {
            if (!inScene.Contains(register[i].Name))
                continue;

            var c = register[i];
            if (!c.Met)
                c = c with { Met = true };
            if (place is not null && !string.Equals(c.Place, place, StringComparison.Ordinal) && present.Contains(c.Name))
                c = Note(c with { Place = place }, new RegisterChange(page, "lieu", "lieu", register[i].Place, place));
            register[i] = c;
        }

        return new RegisterOutcome(register, scene, applied, rejected);
    }

    /// <summary>The narrator's view of the scene: « Jour 3, soir · lieu : la Halle · présents : Ilse, le Maître ».</summary>
    public static string? DescribeScene(SceneSettings settings, SceneState? scene)
    {
        if (scene is null)
            return null;

        var parts = new List<string>();
        if (StoryClock.Describe(settings, scene.ElapsedMinutes) is { } time)
            parts.Add($"moment : {time}");
        if (!string.IsNullOrWhiteSpace(scene.Place))
            parts.Add($"lieu : {scene.Place}");
        if (scene.Present is { Count: > 0 } present)
            parts.Add($"présents : {string.Join(", ", present)}");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static CharacterProfile FromSheet(WorldCharacter c) => new(
        c.Name.Trim(), string.Empty, c.Description ?? string.Empty, string.Empty, [],
        Aliases: c.Aliases, Summary: c.Summary, Secret: c.Secret, Playable: c.Playable, FromUniverse: true,
        Place: string.IsNullOrWhiteSpace(c.Place) ? null : c.Place.Trim(),
        Appearance: c.Appearance, Personality: c.Personality, History: []);

    /// <summary>A first appearance: starting scores and appearance the sheet lacks, inferred from the page.</summary>
    private static CharacterProfile FirstAppearance(
        CharacterProfile entry, IReadOnlyList<AppearanceChange>? appearance, IReadOnlyList<TraitScore>? initial,
        RegisterInput input, List<string> applied, List<string> rejected)
    {
        entry = entry with { Met = true };
        entry = ApplyInitialTraits(entry, initial, input, applied, rejected);

        var current = new Dictionary<string, string>(entry.Appearance ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var change in appearance ?? [])
        {
            if (FieldOf(change.Field, input.AppearanceFields) is not { } field || string.IsNullOrWhiteSpace(change.Value))
                continue;
            if (current.TryGetValue(field, out var existing) && !string.IsNullOrWhiteSpace(existing))
                continue; // A starting value already set stays: changing it needs a proof (ApplyUpdate).

            var value = Clip(change.Value.Trim(), MaxValueLength);
            current[field] = value;
            entry = Note(entry, new RegisterChange(input.PageIndex, "apparence", field, null, value, "première apparition", Blank(change.Proof)));
            applied.Add($"{entry.Name} · {field} : {value}");
        }

        return current.Count == 0 ? entry : entry with { Appearance = current };
    }

    private static CharacterProfile ApplyInitialTraits(
        CharacterProfile entry, IReadOnlyList<TraitScore>? initial, RegisterInput input, List<string> applied, List<string> rejected)
    {
        var scores = new Dictionary<string, int>(entry.Personality ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase);
        var started = new List<string>();
        foreach (var score in initial ?? [])
        {
            if (TraitOf(score.Trait, input.PersonalityTraits) is not { } trait)
            {
                rejected.Add($"{entry.Name} · « {score.Trait} » rejeté : trait hors de la liste de l'univers");
                continue;
            }

            if (scores.ContainsKey(trait))
                continue; // Already scored: only a bounded shift may move it.

            var value = Math.Clamp(score.Score, CharacterSheet.MinScore, CharacterSheet.MaxScore);
            scores[trait] = value;
            entry = Note(entry, new RegisterChange(input.PageIndex, "trait", trait, null, value.ToString(CultureInfo.InvariantCulture), "valeur de départ"));
            started.Add($"{trait} {value}");
        }

        if (started.Count > 0)
            applied.Add($"{entry.Name} · personnalité de départ : {string.Join(", ", started)}");
        return started.Count == 0 ? entry : entry with { Personality = scores };
    }

    private static CharacterProfile ApplyUpdate(
        CharacterProfile entry, CharacterUpdate update, RegisterInput input, IReadOnlyList<CharacterProfile> register,
        List<string> applied, List<string> rejected)
    {
        var page = input.PageIndex;
        var text = input.PageText;

        if (Blank(update.Evolution) is { } evolution && evolution != entry.Evolution)
            entry = entry with { Evolution = Clip(evolution, 240) };

        // Facts: at most three a page, never one already known.
        var known = entry.KeyFacts.Select(StoryCharacters.Normalize).ToHashSet(StringComparer.Ordinal);
        var facts = (update.NewFacts ?? [])
            .Select(f => f?.Trim())
            .Where(f => !string.IsNullOrWhiteSpace(f) && known.Add(StoryCharacters.Normalize(f!)))
            .Take(MaxNewFactsPerPage)
            .Cast<string>()
            .ToList();
        if (facts.Count > 0)
        {
            entry = StoryCharacters.Capped(entry with { KeyFacts = [.. entry.KeyFacts, .. facts] });
            foreach (var fact in facts)
                entry = Note(entry, new RegisterChange(page, "fait", "fait", null, fact));
            applied.Add($"{entry.Name} · {facts.Count} fait{(facts.Count > 1 ? "s" : string.Empty)} nouveau{(facts.Count > 1 ? "x" : string.Empty)}");
        }

        // Other names: only one the page actually uses, and nobody else's.
        foreach (var alias in update.NewAliases ?? [])
        {
            var name = alias?.Trim();
            if (string.IsNullOrWhiteSpace(name) || IndexOf(register, name) >= 0)
                continue;
            if (!Normalize(text).Contains(Normalize(name), StringComparison.Ordinal))
            {
                rejected.Add($"{entry.Name} · autre nom « {name} » rejeté : absent de la page");
                continue;
            }

            entry = Note(entry with { Aliases = MergeNames(entry.Aliases, [name]) }, new RegisterChange(page, "nom", "autre nom", null, name));
            applied.Add($"{entry.Name} · aussi appelé « {name} »");
        }

        // Appearance: a change needs its passage in the page.
        var appearance = new Dictionary<string, string>(entry.Appearance ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        var appearanceChanged = false;
        foreach (var change in update.Appearance ?? [])
        {
            if (FieldOf(change.Field, input.AppearanceFields) is not { } field)
            {
                rejected.Add($"{entry.Name} · « {change.Field} » rejeté : champ hors de la liste de l'univers");
                continue;
            }

            if (string.IsNullOrWhiteSpace(change.Value))
                continue;

            var value = Clip(change.Value.Trim(), MaxValueLength);
            appearance.TryGetValue(field, out var before);
            // The agent reports what the page shows, unchanged values included: the same value, case and
            // punctuation aside, is not a change.
            if (before is not null && string.Equals(Normalize(before).TrimEnd('.'), Normalize(value).TrimEnd('.'), StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(before) && !ProofHolds(change.Proof, text))
            {
                rejected.Add($"{entry.Name} · {field} « {value} » rejeté : passage cité introuvable dans la page");
                continue;
            }

            appearance[field] = value;
            appearanceChanged = true;
            entry = Note(entry, new RegisterChange(page, "apparence", field, Blank(before), value, Proof: Blank(change.Proof)));
            applied.Add(string.IsNullOrWhiteSpace(before) ? $"{entry.Name} · {field} : {value}" : $"{entry.Name} · {field} : {before} → {value}");
        }

        if (appearanceChanged)
            entry = entry with { Appearance = appearance };

        // Personality: a bounded shift, with its passage, on a trait that has a score.
        var scores = new Dictionary<string, int>(entry.Personality ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase);
        var scoresChanged = false;
        foreach (var shift in update.TraitShifts ?? [])
        {
            if (TraitOf(shift.Trait, input.PersonalityTraits) is not { } trait)
            {
                rejected.Add($"{entry.Name} · « {shift.Trait} » rejeté : trait hors de la liste de l'univers");
                continue;
            }

            if (shift.Delta == 0)
                continue;
            if (!scores.TryGetValue(trait, out var before))
            {
                rejected.Add($"{entry.Name} · {trait} rejeté : pas encore de valeur de départ");
                continue;
            }

            if (!ProofHolds(shift.Proof, text))
            {
                rejected.Add($"{entry.Name} · {trait} {Signed(shift.Delta)} rejeté : passage cité introuvable dans la page");
                continue;
            }

            var delta = Math.Clamp(shift.Delta, -MaxTraitShift, MaxTraitShift);
            var after = Math.Clamp(before + delta, CharacterSheet.MinScore, CharacterSheet.MaxScore);
            if (after == before)
                continue;

            scores[trait] = after;
            scoresChanged = true;
            entry = Note(entry, new RegisterChange(
                page, "trait", trait, before.ToString(CultureInfo.InvariantCulture), after.ToString(CultureInfo.InvariantCulture),
                Blank(shift.Reason), Blank(shift.Proof)));
            applied.Add($"{entry.Name} · {trait} {before} → {after} ({Signed(after - before)}{(delta != shift.Delta ? $", borné depuis {Signed(shift.Delta)}" : string.Empty)})");
        }

        return scoresChanged ? entry with { Personality = scores } : entry;
    }

    private static CharacterProfile Note(CharacterProfile entry, RegisterChange change)
    {
        var history = (entry.History ?? []).Append(change).ToList();
        return entry with { History = history.Count > MaxHistory ? history[^MaxHistory..] : history };
    }

    /// <summary>A universe place when the name matches one, else the free text (the story invents places too).</summary>
    private static string? PlaceOf(string? place, IReadOnlyList<string> placeNames)
    {
        if (string.IsNullOrWhiteSpace(place))
            return null;

        var name = Clip(place.Trim(), 80);
        return placeNames.FirstOrDefault(p => StoryCharacters.SameCharacter(p, name)) ?? name;
    }

    private static string? FieldOf(string? field, IReadOnlyList<string> fields)
        => string.IsNullOrWhiteSpace(field) ? null : fields.FirstOrDefault(f => string.Equals(Fold(f), Fold(field), StringComparison.Ordinal));

    private static string? TraitOf(string? trait, IReadOnlyList<string> traits)
        => string.IsNullOrWhiteSpace(trait) ? null : traits.FirstOrDefault(t => string.Equals(Fold(t), Fold(trait), StringComparison.Ordinal));

    private static IReadOnlyList<string>? MergeNames(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        var names = (a ?? []).Concat(b ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count > 0 ? names : null;
    }

    private static bool Mentioned(CharacterProfile c, string normalizedText)
        => Mentioned(c.Name, normalizedText) || (c.Aliases ?? []).Any(a => Mentioned(a, normalizedText));

    /// <summary>
    /// The name, or its first significant word (« Ilse » for « Ilse Varn », « maître » for « Le Maître
    /// cartographe »), appears in the page as a whole word. A false positive only shows the agent one
    /// sheet more.
    /// </summary>
    private static bool Mentioned(string name, string normalizedText)
    {
        var key = Normalize(StoryCharacters.NameKey(name));
        if (key.Length == 0)
            return false;
        if (WholeWord(key, normalizedText))
            return true;

        var first = key.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.Length >= 4);
        return first is not null && WholeWord(first, normalizedText);
    }

    private static bool WholeWord(string words, string text)
        => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(words)}(?![\p{{L}}\p{{N}}])");

    /// <summary>
    /// Lower case, apostrophes and dashes made plain, quotes and emphasis dropped, spacing collapsed
    /// and French spacing before punctuation removed: « Tu es en retard », dit-il reads as the model
    /// quotes it, "Tu es en retard", dit-il.
    /// </summary>
    private static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.ToLowerInvariant())
        {
            var c = ch switch
            {
                '’' or '‘' or 'ʼ' or '`' => '\'',
                '«' or '»' or '“' or '”' or '„' or '"' or '*' or '_' => '\0',
                '—' or '–' or '‑' => '-',
                _ => char.IsWhiteSpace(ch) ? ' ' : ch,
            };
            if (c != '\0')
                sb.Append(c);
        }

        var text = Regex.Replace(sb.ToString(), @"\s+", " ");
        text = Regex.Replace(text, @"\s+([,.;:!?…)])", "$1");
        return Regex.Replace(text, @"\(\s+", "(").Trim();
    }

    /// <summary>A key compared without case or accents (« Volonte » is « volonté »).</summary>
    private static string Fold(string value)
    {
        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch == '-' || ch == '_' ? ' ' : ch);
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ");
    }

    private static string Signed(int value) => value > 0 ? $"+{value}" : value.ToString(CultureInfo.InvariantCulture);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max].TrimEnd();
}

/// <summary>What <see cref="CharacterRegister.Apply"/> needs besides the agent's report.</summary>
/// <param name="Register">The register at the start of the page.</param>
/// <param name="SceneBefore">The scene at the start of the page.</param>
/// <param name="Settings">How the universe tells time.</param>
/// <param name="PageIndex">The page just written.</param>
/// <param name="PageText">Its text, against which every proof is checked.</param>
/// <param name="PersonalityTraits">The universe's traits.</param>
/// <param name="AppearanceFields">The universe's appearance fields.</param>
/// <param name="PlaceNames">The universe's places.</param>
public sealed record RegisterInput(
    IReadOnlyList<CharacterProfile> Register,
    SceneState SceneBefore,
    SceneSettings Settings,
    int PageIndex,
    string PageText,
    IReadOnlyList<string> PersonalityTraits,
    IReadOnlyList<string> AppearanceFields,
    IReadOnlyList<string> PlaceNames);

/// <summary>The register and scene after a page, and what was applied or rejected (Expert trace).</summary>
public sealed record RegisterOutcome(
    IReadOnlyList<CharacterProfile> Register,
    SceneState Scene,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Rejected)
{
    /// <summary>The Expert trace: the scene, then each change applied and each one rejected.</summary>
    public string Describe(SceneSettings settings)
    {
        var sb = new StringBuilder();
        sb.Append("Scène : ").Append(CharacterRegister.DescribeScene(settings, this.Scene) ?? "inconnue");
        if (this.Applied.Count == 0 && this.Rejected.Count == 0)
            sb.Append("\nAucun changement pour les personnages.");
        foreach (var line in this.Applied)
            sb.Append("\n✓ ").Append(line);
        foreach (var line in this.Rejected)
            sb.Append("\n✗ ").Append(line);
        return sb.ToString();
    }
}
