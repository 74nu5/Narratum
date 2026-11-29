using System.Text;
using System.Text.RegularExpressions;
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
        "Résume la DERNIÈRE PAGE en 2 à 3 phrases factuelles, à la troisième personne : qui agit, ce qui se passe, où, "
        + "et ce qui change (objets, blessures, tenue, révélations). N'ajoute rien qui ne soit dans la page. "
        + "Réponds uniquement avec le résumé, sans titre.";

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
    public static string Consistency(IEnumerable<string> establishedFacts, string? authorDirective = null)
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

        // Seen live on 29/11/2026: asked for « robe rouge et pieds nus », the narrator obeyed and the
        // consistency agent put the boots of the register back. What the author asked is no error.
        var directive = string.IsNullOrWhiteSpace(authorDirective)
            ? string.Empty
            : "CONSIGNE DE L'AUTEUR POUR CETTE PAGE (voulue : ce qu'elle demande n'est jamais une incohérence) :\n"
              + authorDirective.Trim() + "\n\n";

        return
            directive
            + "Vérifie que la DERNIÈRE PAGE ne contredit ni la bible de l'univers, ni le résumé, ni la fin de la page "
            + "précédente, ni les faits établis suivants :\n"
            + factList + "\n\n"
            + "Compare surtout les détails concrets, phrase par phrase : tenue et chaussures, objets portés ou tenus, "
            + "blessures, lieux, moment de la journée, qui est présent, ce que chacun sait. Un détail qui change sans "
            + "explication est une incohérence (ex. : pieds nus à une page, en bottes à la suivante).\n"
            + "Un changement que la page explique n'en est pas un (elle retire ses gants : ses mains sont nues). "
            + "N'invente pas d'incohérence : en cas de doute, n'en signale pas.\n\n"
            + "Pour chaque incohérence (" + PageCorrector.MaxCorrections + " au plus), dans « Issues » :\n"
            + "- « Sentence » : la phrase fautive de la DERNIÈRE PAGE, recopiée mot pour mot ;\n"
            + "- « Contradicts » : le fait contredit, et d'où il vient ;\n"
            + "- « Correction » : la même phrase corrigée, en changeant le moins de mots possible, même style, même personne ; "
            + "remplace le détail fautif, n'en ajoute pas un à côté.\n"
            + "« Issues » vide quand la page est cohérente.";
    }

    /// <summary>Facts of a sheet shown to the scene and characters agent: the latest ones.</summary>
    public const int FactsShownPerCharacter = 3;

    /// <summary>
    /// The scene and characters agent (lots 3 and 7): what the page changes — time, place, who is
    /// present, and for each character in the page its new facts, names, appearance and
    /// personality. It only sees the characters of the page (seen live on 29/11/2026: shown the
    /// fifteen sheets of the run, it read 4 108 tokens and wrote 500), and every change must cite
    /// the page: the code applies what it can check and rejects the rest.
    /// </summary>
    /// <param name="sceneBefore">The scene at the start of the page, as the narrator saw it.</param>
    /// <param name="timeMode">How the universe tells time.</param>
    /// <param name="inScene">The register sheets of the characters the page shows.</param>
    /// <param name="otherNames">The names of the other known characters.</param>
    /// <param name="appearanceFields">The universe's appearance fields.</param>
    /// <param name="personalityTraits">The universe's personality traits.</param>
    public static string SceneAndCharacters(
        string? sceneBefore,
        string timeMode,
        IReadOnlyList<CharacterProfile> inScene,
        IReadOnlyList<string> otherNames,
        IReadOnlyList<string> appearanceFields,
        IReadOnlyList<string> personalityTraits)
    {
        var sb = new StringBuilder();
        sb.Append("SCÈNE AU DÉBUT DE LA PAGE : ").Append(sceneBefore ?? "inconnue").Append(" (").Append(timeMode).Append(").\n\n");

        sb.Append("PERSONNAGES CONNUS QUI APPARAISSENT DANS LA PAGE :");
        if (inScene.Count == 0)
            sb.Append(" aucun");
        foreach (var c in inScene)
        {
            sb.Append("\n- ").Append(c.Name);
            if (c.Aliases is { Count: > 0 } aliases)
                sb.Append(" (aussi : ").Append(string.Join(", ", aliases)).Append(')');
            if (!string.IsNullOrWhiteSpace(c.Summary))
                sb.Append(" — ").Append(c.Summary.Trim());
            if (!c.Met)
                sb.Append(" [pas encore rencontré]");
            // Every field, an unknown one as « ? »: the agent sees what is missing as well as what is known.
            if (appearanceFields.Count > 0)
                sb.Append(" | apparence : ").Append(string.Join(" ; ", appearanceFields.Select(f => $"{f} = {AppearanceOf(c, f)}")));
            if (c.Personality is { Count: > 0 } personality)
                sb.Append(" | personnalité : ").Append(string.Join(", ", personality.Select(t => $"{t.Key} {t.Value}")));
            if (c.KeyFacts.Count > 0)
                sb.Append(" | faits récents : ").Append(string.Join(" ; ", c.KeyFacts.TakeLast(FactsShownPerCharacter)));
        }

        sb.Append("\n\nAUTRES PERSONNAGES CONNUS, ABSENTS DE LA PAGE : ")
          .Append(otherNames.Count > 0 ? string.Join(", ", otherNames) : "aucun").Append(".\n")
          .Append("CHAMPS D'APPARENCE PERMIS : ").Append(string.Join(", ", appearanceFields)).Append(".\n")
          .Append("TRAITS DE PERSONNALITÉ PERMIS (notés de 0 à 100) : ").Append(string.Join(", ", personalityTraits)).Append(".\n\n")
          .Append("Rends ce que la DERNIÈRE PAGE montre ou change. Le code compare avec les fiches et vérifie tout : une ")
          .Append("proposition dont le passage cité ne figure pas mot pour mot dans la page est rejetée.\n")
          .Append("« Scene » :\n")
          .Append("- « ElapsedAmount » et « ElapsedUnit » (minute, heure, jour, semaine, mois ou année) : le temps que couvre la page ")
          .Append("depuis la fin de la précédente : le temps que prennent ses actions (quelques échanges ou une exploration : ")
          .Append("de 5 minutes à une heure ; jamais 0) ; un saut annoncé (« trois semaines plus tard ») se compte en entier ;\n")
          .Append("- « Moment » : le moment de la journée à la fin de la page (aube, matin, midi, après-midi, soir ou nuit), ")
          .Append("d'après les indices de la page (soleil haut : midi ; lampes allumées, obscurité : soir ou nuit), même s'il ne change pas ;\n")
          .Append("- « Place » : le lieu à la fin de la page ;\n")
          .Append("- « Present » : les personnages présents à la fin de la page, sous leur nom de fiche.\n")
          .Append("« Updates » : seulement les personnages connus qui apparaissent dans la page, sous leur nom de fiche exact :\n")
          .Append("- « Evolution » : une phrase sur où il en est, vide si rien ne change ;\n")
          .Append("- « NewFacts » : 0 à 3 faits nouveaux et marquants, jamais un fait déjà listé ;\n")
          .Append("- « NewAliases » : un nom que la page lui donne pour la première fois ;\n")
          // Seen live on 29/11/2026: asked what « changes », the agent let « Ilse retire ses gants » go by; asked the
          // state of a whole field, it mixed up worn, held and taken off. It now lists gestures, and the code keeps the
          // inventory.
          // Seen on page 4: the agent also listed the inkwell it used, the candle that went out, and items already
          // noted (866 tokens, 28 s). Only what is new or different from the sheet, and only what is worn.
          .Append("- « Gestures » : chaque geste ou constat de la page sur ce qu'il PORTE ou sur son apparence qui est NOUVEAU ")
          .Append("ou DIFFÉRENT de la fiche ci-dessus, dans l'ordre de la page, même un détail (un objet déjà noté et toujours ")
          .Append("porté ne se répète pas ; un objet tenu, utilisé ou posé à côté de lui n'est pas porté) : « Field » (un champ ")
          .Append("permis ; gants, lunettes, sac, chapeau, ceinture vont dans « accessoires » s'il existe), « Item » (l'objet, ")
          .Append("court : « gants de laine »), « Action » : « met » (il le porte, l'enfile, ou la page le montre porté), ")
          .Append("« retire » (il l'enlève, le range, le perd) ou « change » (pour cheveux, maquillage, style… : la nouvelle ")
          .Append("valeur remplace l'ancienne) — UN seul de ces trois mots, jamais un autre verbe ; retirer puis remettre, ce ")
          .Append("sont deux gestes —, et « Proof » : le passage EXACT de la page qui le montre et qui nomme l'objet ;\n")
          .Append("- « TraitShifts » : pour un trait déjà noté, un écart de -5 à +5, seulement si la page le montre vraiment, ")
          .Append("avec « Reason » et « Proof » (passage exact) ;\n")
          .Append("- « InitialTraits » : pour un personnage pas encore rencontré ou un trait sans note, sa note de 0 à 100, ")
          .Append("seulement si la page la laisse deviner.\n")
          .Append("« Newcomers » : les personnes ou créatures qui apparaissent pour la première fois (jamais un lieu, jamais un objet, jamais un ")
          .Append("personnage connu sous un autre nom) : « Name », « Role », « Summary » (une phrase), « Proof » (le passage exact ")
          .Append("où il apparaît), « Gestures » et « InitialTraits » d'après la page.\n")
          .Append("Laisse une liste vide quand la page n'en dit rien. N'invente rien que la page ne montre pas.");

        return sb.ToString();
    }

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
    {
        var sb = new StringBuilder("FICHES À COMPLÉTER :");
        foreach (var c in characters)
        {
            sb.Append("\n- ").Append(c.Name);
            if (!string.IsNullOrWhiteSpace(c.Summary))
                sb.Append(" — ").Append(c.Summary.Trim());
            if (!string.IsNullOrWhiteSpace(c.Description))
                sb.Append(" — ").Append(c.Description.Trim());
            var missingFields = appearanceFields.Where(f => !(c.Appearance?.Any(a => string.Equals(a.Key, f, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(a.Value)) ?? false)).ToList();
            var missingTraits = personalityTraits.Where(t => !(c.Personality?.Keys.Any(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase)) ?? false)).ToList();
            if (c.Appearance is { Count: > 0 } known)
                sb.Append("\n  déjà noté : ").Append(string.Join(" ; ", known.Select(a => $"{a.Key} = {a.Value}")));
            if (c.Personality is { Count: > 0 } scored)
                sb.Append("\n  déjà noté : ").Append(string.Join(", ", scored.Select(t => $"{t.Key} {t.Value}")));
            if (missingFields.Count > 0)
                sb.Append("\n  apparence à donner : ").Append(string.Join(", ", missingFields));
            if (missingTraits.Count > 0)
                sb.Append("\n  traits à noter : ").Append(string.Join(", ", missingTraits));
        }

        sb.Append("\n\nPour chaque personnage, donne une valeur pour CHAQUE champ d'apparence et CHAQUE trait listés « à donner » ")
          .Append("ou « à noter », sans toucher à ce qui est déjà noté :\n")
          .Append("- « Appearance » : « Field » et « Value » (court ; ce qu'il porte au moment de la page, cohérent avec la ")
          .Append("description, le genre et l'époque de l'histoire ; « aucun » quand il n'y en a pas, par exemple pas de tatouage) ;\n")
          .Append("- « Personality » : « Trait » et « Score » de 0 (pas du tout) à 100 (extrêmement), cohérent avec la ")
          .Append("description, le rôle et ce que la page montre.\n")
          .Append("Ne laisse aucun champ ni aucun trait de côté.");
        return sb.ToString();
    }

    /// <summary>The choice agent: exactly three ways forward from the page.</summary>
    /// <param name="played">The character the player plays (lot 4): each choice is then one of their actions.</param>
    public static string Choices(string? played = null, string? person = null) =>
        (string.IsNullOrWhiteSpace(played) ? string.Empty : $"Le joueur incarne {played.Trim()} : chaque suite est une action de {played.Trim()}.\n")
        // Seen live on 29/11/2026: in a story told with « je », the choices spoke to the player as « tu ».
        + (string.IsNullOrWhiteSpace(played) ? string.Empty : Narration.Normalize(person) switch
        {
            Narration.FirstPerson => "Écris les descriptions à la première personne, comme le récit (« je »), jamais « tu » ni « vous ».\n",
            Narration.SecondPerson => "Écris les descriptions à la deuxième personne, comme le récit (« tu »).\n",
            _ => $"Écris les descriptions à la troisième personne, comme le récit (« {played.Trim()} », « elle », « il »).\n",
        })
        + "Propose EXACTEMENT 3 suites possibles à la dernière page, nettement différentes les unes des autres, "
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
