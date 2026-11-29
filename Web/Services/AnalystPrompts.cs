using System.Text;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// The prompts of the analysis agents (step 2 of the LM Studio design). Every analysis call of a
/// page sends the same system prompt and opens its message with the same context, in a fixed
/// order — bible › summary › end of the previous page › intent › page — so llama.cpp reads that
/// prefix once and reuses it
/// from the second agent on (design 2.E: 16.5 s → 2.4 s measured on Cydonia). What tells the
/// agents apart comes last: their own instruction. Temperatures stay per agent: they don't enter
/// the cache.
/// </summary>
public static class AnalystPrompts
{
    /// <summary>
    /// Forces French output whatever the language of the material above. Kept as a safety net now
    /// that every prompt is written in French.
    /// </summary>
    public const string FrenchOnly =
        "IMPORTANT : rédige ta réponse EXCLUSIVEMENT en français, quelle que soit la langue des instructions ou du contexte ci-dessus.";

    /// <summary>The one system prompt of every analysis agent.</summary>
    public const string System =
        "Tu es l'analyste d'un récit interactif écrit en français. Tu n'écris pas l'histoire : tu l'examines "
        + "et tu réponds exactement à la consigne placée à la fin du message. Tu t'appuies uniquement sur le texte "
        + "fourni et tu n'inventes rien qui n'en découle. " + FrenchOnly;

    private const string NotStarted = "(histoire à peine commencée)";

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
        var sb = new StringBuilder();
        AppendBible(sb, world);

        sb.Append("RÉSUMÉ DE L'HISTOIRE AVANT CETTE PAGE :\n")
          .Append(string.IsNullOrWhiteSpace(summary) ? NotStarted : summary.Trim())
          .Append("\n\n");

        if (!string.IsNullOrWhiteSpace(previousPage))
        {
            var end = previousPage.Trim();
            if (end.Length > PreviousPageChars)
                end = "..." + end[^PreviousPageChars..];
            sb.Append("FIN DE LA PAGE PRÉCÉDENTE :\n").Append(end).Append("\n\n");
        }

        if (!string.IsNullOrWhiteSpace(intent))
            sb.Append("INTENTION DU JOUEUR POUR CETTE PAGE :\n").Append(intent.Trim()).Append("\n\n");

        sb.Append("DERNIÈRE PAGE :\n")
          .Append(string.IsNullOrWhiteSpace(page) ? "(scène à peine commencée)" : page.Trim());

        return sb.ToString();
    }

    /// <summary>A full request message: the shared context, then this agent's own instruction.</summary>
    public static string Request(string context, string agentName, string instruction)
        => context + "\n\n=== CONSIGNE : " + agentName.ToUpperInvariant() + " ===\n" + instruction.Trim() + "\n\n" + FrenchOnly;

    /// <summary>
    /// The page summary (step 3), run after the page is saved with the other analysts, on the
    /// shared context: the first level of the memory, written once per page.
    /// </summary>
    public static string PageSummary() =>
        "Résume la DERNIÈRE PAGE en 2 à 3 phrases factuelles : qui agit, ce qui se passe, où, et ce qui "
        + "change (objets, blessures, tenue, révélations). N'ajoute rien qui ne soit dans la page. "
        + "Réponds uniquement avec le résumé.";

    /// <summary>
    /// A page summary written on its own, when an older page has none (a story begun before step 3,
    /// or a failed agent): the bible and the page, nothing else.
    /// </summary>
    public static string StandalonePageSummary(StoryWorld? world, int pageIndex, string text)
        => Request(
            Bible(world) + $"PAGE {pageIndex} :\n" + (string.IsNullOrWhiteSpace(text) ? "(page vide)" : text.Trim()),
            "Résumé de page",
            "Résume cette page en 2 à 3 phrases factuelles : qui agit, ce qui se passe, où, et ce qui change "
            + "(objets, blessures, tenue, révélations). N'ajoute rien qui ne soit dans la page. "
            + "Réponds uniquement avec le résumé.");

    /// <summary>A chapter summary, merged from its pages' summaries when it closes (decision D8).</summary>
    public static string ChapterSummary(StoryWorld? world, int number, IReadOnlyList<(int PageIndex, string Summary)> pages)
        => Request(
            Bible(world) + $"RÉSUMÉS DES PAGES DU CHAPITRE {number} :\n"
                + string.Join("\n", pages.Select(p => $"- Page {p.PageIndex} : {p.Summary.Trim()}")),
            "Résumé de chapitre",
            "Fusionne ces résumés en un résumé du chapitre de 4 à 6 phrases, factuel et chronologique. Garde les "
            + "moments marquants, y compris ceux de la mise en place, les personnages, les objets et les lieux "
            + "importants, et l'état dans lequel le chapitre laisse l'histoire. Réponds uniquement avec le résumé.");

    /// <summary>The global summary, rolled forward with the chapter that just closed.</summary>
    public static string GlobalSummary(StoryWorld? world, string? previousGlobal, int number, string chapterSummary)
        => Request(
            Bible(world)
                + (string.IsNullOrWhiteSpace(previousGlobal) ? string.Empty : "RÉSUMÉ GLOBAL DE L'HISTOIRE JUSQU'ICI :\n" + previousGlobal.Trim() + "\n\n")
                + $"CHAPITRE {number}, QUI VIENT DE SE CLORE :\n" + chapterSummary.Trim(),
            "Résumé global",
            "Rédige le nouveau résumé global de toute l'histoire en 6 à 10 phrases factuelles et chronologiques : "
            + "garde l'essentiel de ce qui précède, ajoute ce chapitre, et termine sur la situation actuelle. "
            + "N'invente rien. Réponds uniquement avec le résumé.");

    /// <summary>The most established facts the consistency agent gets.</summary>
    public const int MaxConsistencyFacts = 40;

    /// <summary>
    /// The consistency agent: the page against the bible, the previous page and the facts the
    /// story has established. Seen live on 29/11/2026: given no facts, it let a barefoot heroine
    /// run in boots — so it now gets the characters' facts (« Livia : marche pieds nus… ») and is
    /// pointed at the concrete details a page tends to contradict.
    /// </summary>
    /// <param name="establishedFacts">Facts established along the story, beyond the bible.</param>
    public static string Consistency(IEnumerable<string> establishedFacts)
    {
        var facts = establishedFacts
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxConsistencyFacts)
            .ToList();

        var factList = facts.Count == 0
            ? "(aucun fait établi en dehors de la bible)"
            : string.Join("\n", facts.Select((f, i) => $"{i + 1}. {f}"));

        return
            "Vérifie que la DERNIÈRE PAGE ne contredit ni la bible de l'univers, ni le résumé, ni la fin de la page "
            + "précédente, ni les faits établis suivants :\n"
            + factList + "\n\n"
            + "Compare surtout les détails concrets, phrase par phrase : tenue et chaussures, objets portés ou tenus, "
            + "blessures, lieux, moment de la journée, qui est présent, ce que chacun sait. Un détail qui change sans "
            + "explication est une incohérence (ex. : pieds nus à une page, en bottes à la suivante).\n"
            + "Réponds brièvement : une incohérence par ligne, en citant la page et le fait contredit, "
            + "ou écris « Aucune incohérence ».";
    }

    /// <summary>Facts of a sheet shown to the character agent: the latest ones, the rest is kept by the merge.</summary>
    public const int FactsShownPerCharacter = 8;

    /// <summary>
    /// The character agent: reports what the new page adds to the sheets, which code then merges
    /// (task 2.8), so a character's evolution carries over without rereading the whole story.
    /// </summary>
    /// <param name="previousRoster">The roster after the previous page; empty on the first pages.</param>
    /// <param name="knownNames">The characters the story started with.</param>
    public static string Characters(IReadOnlyList<CharacterProfile> previousRoster, IReadOnlyList<string> knownNames)
    {
        var sb = new StringBuilder();
        sb.Append("Personnages connus au départ : ")
          .Append(knownNames.Count > 0 ? string.Join(", ", knownNames) : "(aucun personnage prédéfini)")
          .Append(".\n\n");

        if (previousRoster.Count > 0)
        {
            sb.Append("FICHES ACTUELLES (avant la dernière page) :\n");
            foreach (var c in previousRoster)
            {
                sb.Append("- ").Append(c.Name);
                if (!string.IsNullOrWhiteSpace(c.Role))
                    sb.Append(" (").Append(c.Role).Append(')');
                if (!string.IsNullOrWhiteSpace(c.Description))
                    sb.Append(" : ").Append(c.Description);
                if (!string.IsNullOrWhiteSpace(c.Evolution))
                    sb.Append(" | Évolution : ").Append(c.Evolution);
                if (c.KeyFacts.Count > 0)
                    sb.Append(" | Faits : ").Append(string.Join(" ; ", c.KeyFacts.TakeLast(FactsShownPerCharacter)));
                sb.Append('\n');
            }

            // The sheets are merged by code (task 2.8): the agent only reports what the page adds. Seen
            // live on 29/11/2026: rewriting every sheet in full had reached 2 249 tokens and 82 s,
            // past the answer's limit.
            sb.Append('\n')
              .Append("Donne UNIQUEMENT ce que la DERNIÈRE PAGE apporte : les personnages qui y apparaissent ou y agissent, ")
              .Append("et pour chacun ses NOUVEAUX faits marquants (0 à 3), sans recopier ceux déjà listés. ")
              .Append("Les personnages absents de la page peuvent être omis : leurs fiches sont conservées. ")
              .Append("Ne mets à jour le rôle, la description ou l'évolution que s'ils changent (sinon laisse-les vides). ")
              .Append("Garde le nom exact d'une fiche existante.\n");
        }
        else
        {
            sb.Append("Recense TOUS les personnages présents dans l'histoire (résumé et dernière page).\n");
        }

        sb.Append("Pour chacun :\n")
          .Append("- « Name » : le nom ou un descripteur (ex. « Le Gardien ») ; uniquement des personnes ou des créatures, pas des objets ;\n")
          .Append("- « Role » : sa fonction narrative (protagoniste, allié, adversaire, mentor…) ;\n")
          .Append("- « Description » : une description concise (5 à 15 mots) ;\n")
          .Append("- « Evolution » : comment il évolue au fil de l'histoire (vide si trop tôt) ;\n")
          .Append("- « KeyFacts » : les faits marquants le concernant (liste courte).\n\n")
          .Append("Reste strictement factuel : n'invente rien qui ne découle pas du texte.");

        return sb.ToString();
    }

    /// <summary>The choice agent: exactly three ways forward from the page.</summary>
    public static string Choices() =>
        "Propose EXACTEMENT 3 suites possibles à la dernière page, nettement différentes les unes des autres, "
        + "sans qu'aucune ne soit évidemment meilleure. Pour chaque choix :\n"
        + "- « Text » : l'action, à l'infinitif, 8 à 15 mots ;\n"
        + "- « Description » : la conséquence pressentie, intrigante, 15 à 25 mots.\n"
        + "Si la bible fixe un objectif à l'histoire, au moins une des trois suites doit en rapprocher le récit.\n"
        + "Adapte le ton à celui du récit.";

    /// <summary>The secret agent: what the reader just learned, and what only the narrator knows.</summary>
    public static string Secrets() =>
        "Identifie 0 à 3 informations secrètes de la dernière page. Pour chacune :\n"
        + "- « Content » : le secret, en une phrase ;\n"
        + "- « Category » : « plot », « character » ou « location » ;\n"
        + "- « IsRevealed » : true si le lecteur vient de le découvrir dans le texte ; "
        + "false si c'est un élément que SEUL le narrateur sait (préparation d'un rebondissement futur, non montré au joueur).\n\n"
        + "Vise environ un tiers de secrets révélés et deux tiers cachés. Appuie-toi sur le texte ; "
        + "les secrets cachés peuvent préparer la suite.";

    /// <summary>The image-prompt agent: one dense visual description of the page.</summary>
    public static string ImagePrompt() =>
        "Rédige un UNIQUE prompt visuel décrivant la scène de la dernière page pour un générateur d'images : "
        + "cadre, décor, personnages, ambiance et lumière, en une à deux phrases denses. "
        + "Style illustration / art numérique, cinématographique. Aucun texte ni dialogue dans l'image. "
        + "Réponds uniquement avec le prompt, sans préambule.";

    private static string Bible(StoryWorld? world)
    {
        var sb = new StringBuilder();
        AppendBible(sb, world);
        return sb.ToString();
    }

    private static void AppendBible(StringBuilder sb, StoryWorld? world)
    {
        if (world is null)
            return;

        sb.Append("BIBLE DE L'UNIVERS (référence permanente) :\n")
          .Append(world.ToPromptSection())
          .Append("\n\n");
    }
}
