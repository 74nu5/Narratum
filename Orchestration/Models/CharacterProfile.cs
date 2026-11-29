namespace Narratum.Orchestration.Models;

/// <summary>
/// Fiche structurée d'un personnage à un instant de l'histoire.
/// </summary>
public sealed record CharacterProfile(
    string Name,
    string Role,
    string Description,
    string Evolution,
    IReadOnlyList<string> KeyFacts);

/// <summary>
/// Enveloppe de sortie structurée pour l'agent Personnages (racine objet, plus fiable
/// qu'un tableau nu face à un schéma JSON).
/// </summary>
public sealed record CharacterRoster(IReadOnlyList<CharacterProfile> Characters);

/// <summary>Aides autour du casting : nettoie une liste de fiches potentiellement bruitée.</summary>
public static class StoryCharacters
{
    /// <summary>
    /// Écarte les fiches sans nom, dédoublonne par nom (insensible à la casse), trime les champs.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Clean(IEnumerable<CharacterProfile>? characters)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CharacterProfile>();

        foreach (var c in characters ?? [])
        {
            if (c is null || string.IsNullOrWhiteSpace(c.Name))
                continue;

            var name = c.Name.Trim();
            if (!seen.Add(name))
                continue;

            result.Add(new CharacterProfile(
                name,
                (c.Role ?? string.Empty).Trim(),
                (c.Description ?? string.Empty).Trim(),
                (c.Evolution ?? string.Empty).Trim(),
                (c.KeyFacts ?? [])
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => f.Trim())
                    .ToList()));
        }

        return result;
    }

    /// <summary>Faits gardés par personnage : assez pour la continuité, sans gonfler les prompts.</summary>
    public const int MaxFactsPerCharacter = 20;

    /// <summary>Les premiers faits d'un personnage, souvent ses traits, ne sont jamais écartés.</summary>
    public const int FoundingFacts = 5;

    /// <summary>
    /// Fusionne la fiche de la page précédente et celle que l'agent vient de produire. Vu le
    /// 29/11/2026 : le modèle, prié de compléter les fiches, ne rendait parfois que les faits de la
    /// page (10 faits puis 5). La fusion ne dépend donc pas de lui : les faits s'ajoutent (sans
    /// doublon), un personnage oublié est gardé, un champ vide reprend l'ancienne valeur.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Merge(
        IReadOnlyList<CharacterProfile> previous, IReadOnlyList<CharacterProfile> updated)
    {
        // The previous roster goes through the same merge, so a duplicate saved before the names
        // were compared this way is folded back into one sheet.
        var result = new List<CharacterProfile>();
        foreach (var fresh in Clean(previous).Concat(Clean(updated)))
        {
            var index = result.FindIndex(c => SameCharacter(c.Name, fresh.Name));
            if (index < 0)
            {
                result.Add(Capped(fresh));
                continue;
            }

            var old = result[index];
            result[index] = Capped(new CharacterProfile(
                fresh.Name.Length >= old.Name.Length ? fresh.Name : old.Name,
                Prefer(fresh.Role, old.Role),
                Prefer(fresh.Description, old.Description),
                Prefer(fresh.Evolution, old.Evolution),
                old.KeyFacts
                    .Concat(fresh.KeyFacts)
                    .DistinctBy(Normalize, StringComparer.Ordinal)
                    .ToList()));
        }

        return result;
    }

    /// <summary>
    /// « Livia » et « Livia Sombreverre » sont la même personne, comme « L'homme voûté » et
    /// « Homme voûté (Commanditaire) » (vu le 29/11) ; « Le Verrier » et « Les Verriers », non.
    /// </summary>
    private static bool SameCharacter(string a, string b)
    {
        var (x, y) = (NameKey(a), NameKey(b));
        if (x.Length == 0 || y.Length == 0)
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        if (x == y)
            return true;

        var (shorter, longer) = x.Length <= y.Length ? (x, y) : (y, x);
        return longer.StartsWith(shorter + " ", StringComparison.Ordinal);
    }

    private static readonly string[] Articles = ["l'", "l’", "le ", "la ", "les ", "un ", "une "];

    /// <summary>Le nom sans précision entre parenthèses, sans article, en minuscules.</summary>
    private static string NameKey(string name)
    {
        var key = System.Text.RegularExpressions.Regex.Replace(name, @"\([^)]*\)", " ").Trim().ToLowerInvariant();
        key = System.Text.RegularExpressions.Regex.Replace(key, @"\s+", " ");
        foreach (var article in Articles)
        {
            if (key.StartsWith(article, StringComparison.Ordinal))
                return key[article.Length..].TrimStart();
        }

        return key;
    }

    private static string Prefer(string fresh, string old) => string.IsNullOrWhiteSpace(fresh) ? old : fresh;

    private static string Normalize(string fact) => fact.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>Garde les premiers faits et les plus récents quand il y en a trop.</summary>
    private static CharacterProfile Capped(CharacterProfile c)
        => c.KeyFacts.Count <= MaxFactsPerCharacter
            ? c
            : c with
            {
                KeyFacts = [.. c.KeyFacts.Take(FoundingFacts), .. c.KeyFacts.TakeLast(MaxFactsPerCharacter - FoundingFacts)],
            };
}
