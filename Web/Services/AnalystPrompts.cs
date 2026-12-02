using System.Text.RegularExpressions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services.Prompting;
using static Narratum.Web.Services.Prompting.PromptTemplates;

namespace Narratum.Web.Services;

/// <summary>
/// The prompts of the analysis agents (step 2 of the LM Studio design). Every analysis call of a
/// page sends the same system prompt and opens its message with the same context, in a fixed
/// order — bible › summary › end of the previous page › intent › page — so llama.cpp reads that
/// prefix once and reuses it from the second agent on (design 2.E: 16.5 s → 2.4 s measured on
/// Cydonia). What tells the agents apart comes last: their own instruction. Temperatures stay per
/// agent: they don't enter the cache.
/// <para>
/// The wordings live in <c>Prompts/analyste</c>, <c>Prompts/memoire</c> and <c>Prompts/commun</c>
/// (étape 1 of « conception-prompts »): these methods prepare the data and render them.
/// </para>
/// </summary>
public static class AnalystPrompts
{
    /// <summary>
    /// Forces French output whatever the language of the material above. Kept as a safety net now
    /// that every prompt is written in French.
    /// </summary>
    public static readonly string FrenchOnly = Text("commun/francais");

    /// <summary>The one system prompt of every analysis agent.</summary>
    public static readonly string System = Text("analyste/systeme");

    /// <summary>
    /// How much of the previous page the analysts see: enough to check what the page continues
    /// (a heroine barefoot on one page must not run in boots on the next).
    /// </summary>
    public const int PreviousPageChars = 1200;

    /// <summary>
    /// The context shared by every analysis agent of a page: the bible, the summary of the story
    /// before the page, the end of the previous page, the player's intent and the page itself.
    /// </summary>
    /// <param name="world">The world bible, or null for stories created without one.</param>
    /// <param name="summary">The summary of the story before this page, or null.</param>
    /// <param name="intent">What the player asked for this page, or null.</param>
    /// <param name="page">The page to analyse.</param>
    /// <param name="previousPage">The page before it, or null on the first page.</param>
    public static string PageContext(StoryWorld? world, string? summary, string? intent, string page, string? previousPage = null)
    {
        var end = Trimmed(previousPage);
        if (end.Length > PreviousPageChars)
            end = "..." + end[^PreviousPageChars..];

        return Text("analyste/contexte", new()
        {
            ["bible"] = world?.ToPromptSection() ?? string.Empty,
            ["resume"] = Trimmed(summary),
            ["fin"] = end,
            // « Poursuis naturellement… » is the narrator's order, not the player's (audit C16).
            ["intention"] = intent?.Trim() == GenerationService.AutoContinueIntent
                ? "(aucun choix : le joueur laisse l'histoire continuer d'elle-même)"
                : Trimmed(intent),
            ["page"] = Trimmed(page),
        });
    }

    /// <summary>A full request message: the shared context, then this agent's own instruction.</summary>
    public static string Request(string context, string agentName, string instruction)
        => Text("analyste/requete", new()
        {
            ["contexte"] = context,
            ["agent"] = agentName.ToUpperInvariant(),
            ["consigne"] = instruction.Trim(),
            ["francais"] = FrenchOnly,
        });

    /// <summary>
    /// The page summary (step 3), run after the page is saved with the other analysts, on the
    /// shared context: the first level of the memory, written once per page.
    /// </summary>
    public static string PageSummary() => Text("analyste/resume-de-page");

    /// <summary>
    /// A page summary without what the model put around it (seen live on 29/11/2026 with Cydonia
    /// IQ3_XXS): a « Résumé de la dernière page : » heading, a « === CONSIGNE … » line. Null when
    /// nothing is left.
    /// </summary>
    public static string? CleanPageSummary(string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
            return null;

        var lines = summary.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => !l.StartsWith("===", StringComparison.Ordinal))
            .ToList();
        if (lines.FirstOrDefault(l => l.Length > 0) is { } first
            && Regex.IsMatch(first, @"^\**\s*r[ée]sum[ée]\b[^.!?]{0,40}:\s*\**$", RegexOptions.IgnoreCase))
            lines.Remove(first);

        var cleaned = string.Join("\n", lines).Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>
    /// A page summary written on its own, when an older page has none (a story begun before step 3,
    /// or a failed agent): the bible and the page, nothing else.
    /// </summary>
    public static string StandalonePageSummary(StoryWorld? world, int pageIndex, string text)
        => Text("memoire/resume-page-isolee", new()
        {
            ["bible"] = world?.ToPromptSection() ?? string.Empty,
            ["index"] = pageIndex,
            ["texte"] = Trimmed(text),
            ["francais"] = FrenchOnly,
        });

    /// <summary>A chapter summary, merged from its pages' summaries when it closes (decision D8).</summary>
    public static string ChapterSummary(StoryWorld? world, int number, IReadOnlyList<(int PageIndex, string Summary)> pages)
        => Text("memoire/resume-chapitre", new()
        {
            ["bible"] = world?.ToPromptSection() ?? string.Empty,
            ["numero"] = number,
            ["pages"] = List(pages, p => new Dictionary<string, object?> { ["index"] = p.PageIndex, ["resume"] = p.Summary.Trim() }),
            ["francais"] = FrenchOnly,
        });

    /// <summary>The global summary, rolled forward with the chapter that just closed.</summary>
    public static string GlobalSummary(StoryWorld? world, string? previousGlobal, int number, string chapterSummary)
        => Text("memoire/resume-global", new()
        {
            ["bible"] = world?.ToPromptSection() ?? string.Empty,
            ["precedent"] = Trimmed(previousGlobal),
            ["numero"] = number,
            ["chapitre"] = chapterSummary.Trim(),
            ["francais"] = FrenchOnly,
        });

    /// <summary>The most established facts the consistency agent gets.</summary>
    public const int MaxConsistencyFacts = 40;

    /// <summary>
    /// The consistency agent: the page against the bible, the previous page and the facts the
    /// story has established. Seen live on 29/11/2026: given no facts, it let a barefoot heroine
    /// run in boots — so it now gets the characters' facts (« Livia : marche pieds nus… ») and is
    /// pointed at the concrete details a page tends to contradict.
    /// </summary>
    /// <param name="establishedFacts">Facts established along the story, beyond the bible.</param>
    public static string Consistency(IEnumerable<string> establishedFacts, string? authorDirective = null)
        => Text("analyste/coherence", new()
        {
            ["consigne"] = Trimmed(authorDirective),
            ["faits"] = List(establishedFacts
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => f.Trim())
                .Distinct(StringComparer.Ordinal)
                .Take(MaxConsistencyFacts), f => f),
            ["maxCorrections"] = PageCorrector.MaxCorrections,
        });

    /// <summary>Facts of a sheet shown to the scene and characters agent: the latest ones.</summary>
    public const int FactsShownPerCharacter = 3;

    /// <summary>
    /// The scene agent (P4 of the prompt audit): time, place and who is present at the end of the
    /// page. A new place and more than an hour must cite the page; the code checks the passages.
    /// </summary>
    /// <param name="sceneBefore">The scene at the start of the page, as the narrator saw it.</param>
    /// <param name="timeMode">How the universe tells time.</param>
    /// <param name="jumped">The author's jump put the page there (the page plan).</param>
    /// <param name="names">The names of the known characters.</param>
    /// <param name="placeNames">The universe's places.</param>
    /// <param name="speakersLeftOut">The scene guard's reminder: who speaks or acts in the page, left out of the previous answer.</param>
    public static string Scene(
        string? sceneBefore, string timeMode, bool jumped, IEnumerable<string> names, IEnumerable<string> placeNames,
        IEnumerable<string>? speakersLeftOut = null, IEnumerable<string>? inventedPassages = null)
        => Text("analyste/scene", new()
        {
            ["scene"] = sceneBefore ?? "inconnue",
            ["modeTemps"] = timeMode,
            ["saut"] = jumped,
            ["noms"] = List(names, n => n),
            ["lieux"] = List(placeNames, l => l),
            ["rappel"] = List(speakersLeftOut, n => n),
            ["inventes"] = List(inventedPassages, p => p),
        });

    /// <summary>
    /// The counters agent: how much the page moves each of the universe's counters, by its rule, with
    /// the passage that shows it. It is told what the author knows (the characters' secrets), to tell
    /// a lie from the truth; its answer is numbers and a passage of the page, never sent to the narrator.
    /// </summary>
    public static string Counters(
        IEnumerable<(StoryCounter Counter, int Value)> counters, IEnumerable<(string Name, string Secret)> secrets)
        => Text("analyste/compteurs", new()
        {
            ["compteurs"] = List(counters, c => new Dictionary<string, object?>
            {
                ["nom"] = c.Counter.Name,
                ["valeur"] = c.Value,
                ["regle"] = Trimmed(c.Counter.Rule),
                ["baisse"] = !c.Counter.OnlyUp,
            }),
            ["secrets"] = List(secrets, s => new Dictionary<string, object?> { ["nom"] = s.Name, ["secret"] = s.Secret.Trim() }),
        });

    /// <summary>
    /// The characters agent (lots 3 and 7): for each character the page changes, its new facts,
    /// names, appearance and personality. It only sees the characters of the page, and every change
    /// must cite the page: the code applies what it can check and rejects the rest.
    /// </summary>
    /// <param name="sceneBefore">The scene at the start of the page, as the narrator saw it.</param>
    /// <param name="timeMode">How the universe tells time.</param>
    /// <param name="inScene">The register sheets of the characters the page shows.</param>
    /// <param name="otherNames">The names of the other known characters.</param>
    /// <param name="appearanceFields">The universe's appearance fields.</param>
    /// <param name="personalityTraits">The universe's personality traits.</param>
    public static string Characters(
        string? sceneBefore,
        string timeMode,
        IReadOnlyList<CharacterProfile> inScene,
        IReadOnlyList<string> otherNames,
        IReadOnlyList<string> appearanceFields,
        IReadOnlyList<string> personalityTraits)
        => Text("analyste/personnages", new()
        {
            ["scene"] = sceneBefore ?? "inconnue",
            ["modeTemps"] = timeMode,
            ["personnages"] = List(inScene, c => new Dictionary<string, object?>
            {
                ["nom"] = c.Name,
                ["alias"] = List(c.Aliases, a => a),
                ["resume"] = Trimmed(c.Summary),
                ["pasRencontre"] = !c.Met,
                // Every field, an unknown one as « ? »: the agent sees what is missing as well as what is known.
                ["apparence"] = List(appearanceFields, f => new Dictionary<string, object?> { ["champ"] = f, ["valeur"] = AppearanceOf(c, f) }),
                ["personnalite"] = List(c.Personality, t => new Dictionary<string, object?> { ["trait"] = t.Key, ["score"] = t.Value }),
                ["faits"] = List(c.KeyFacts.TakeLast(FactsShownPerCharacter), f => f),
            }),
            ["absents"] = List(otherNames, n => n),
            ["champs"] = List(appearanceFields, f => f),
            ["traits"] = List(personalityTraits, t => t),
        });

    private static string AppearanceOf(CharacterProfile c, string field)
        => c.Appearance is { } appearance
           && appearance.FirstOrDefault(a => string.Equals(a.Key, field, StringComparison.OrdinalIgnoreCase)) is { Value: { Length: > 0 } value }
           && !CharacterRegister.IsPlaceholder(value)
            ? value
            : "?";

    /// <summary>
    /// The sheets agent: a value for every appearance field and every trait the sheets lack, so that
    /// every register is full before the player's first choice (author's rule of 29/11/2026), then
    /// for each character at their first appearance.
    /// </summary>
    public static string CompleteSheets(
        IReadOnlyList<CharacterProfile> characters, IReadOnlyList<string> appearanceFields, IReadOnlyList<string> personalityTraits)
        => Text("analyste/fiches", new()
        {
            ["personnages"] = List(characters, c => new Dictionary<string, object?>
            {
                ["nom"] = c.Name,
                ["resume"] = Trimmed(c.Summary),
                ["description"] = Trimmed(c.Description),
                ["apparenceNotee"] = List(c.Appearance, a => new Dictionary<string, object?> { ["champ"] = a.Key, ["valeur"] = a.Value }),
                ["personnaliteNotee"] = List(c.Personality, t => new Dictionary<string, object?> { ["trait"] = t.Key, ["score"] = t.Value }),
                ["champsManquants"] = List(appearanceFields.Where(f => !(c.Appearance?.Any(a => string.Equals(a.Key, f, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(a.Value)) ?? false)), f => f),
                ["traitsManquants"] = List(personalityTraits.Where(t => !(c.Personality?.Keys.Any(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase)) ?? false)), t => t),
            }),
        });

    /// <summary>The choice agent: exactly three ways forward from the page.</summary>
    /// <param name="played">The character the player plays (lot 4): each choice is then one of their actions.</param>
    public static string Choices(string? played = null, string? person = null)
        => Text("analyste/choix", new()
        {
            ["joue"] = Trimmed(played),
            ["personne"] = Narration.Normalize(person),
        });

    /// <summary>The secret agent: what the reader just learned, and what only the narrator knows.</summary>
    public static string Secrets() => Text("analyste/secrets");

    /// <summary>The image-prompt agent: one dense visual description of the page.</summary>
    public static string ImagePrompt() => Text("analyste/prompt-image");
}
