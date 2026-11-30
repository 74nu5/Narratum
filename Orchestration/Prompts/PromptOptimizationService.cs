using Narratum.Domain;
using Narratum.Orchestration.Models;
using Narratum.State;

namespace Narratum.Orchestration.Prompts;

/// <summary>
/// Service for building optimized prompts with rich context.
/// Improves narrative quality through detailed, contextual prompts. The prompts are written in
/// French: the stories are, and models follow a prompt better in the language they must answer in.
/// </summary>
public class PromptOptimizationService
{
    /// <summary>
    /// How much of the previous page the narrator sees verbatim, for continuity of voice and
    /// scene. The summary covers the rest of the story.
    /// </summary>
    public const int PreviousNarrativeChars = 1200;

    /// <summary>
    /// Builds an optimized prompt for narrative generation.
    /// </summary>
    /// <remarks>
    /// With <c>includeIntent</c> false, the caller states the intent itself, last in the prompt:
    /// the header then stays the same from one page to the next. With <c>includeState</c> false,
    /// the lines drawn from the story state's event history (progress, characters present, recent
    /// events) are left out, for a caller that does not record events: they would always read
    /// « 0 événements » and « L'histoire commence à peine ».
    /// </remarks>
    public string BuildOptimizedNarratorPrompt(
        StoryState state,
        NarrativeIntent intent,
        string? previousNarrative = null,
        string? genre = null,
        string? tone = null,
        bool includeIntent = true,
        bool includeState = true)
    {
        var worldName = state.WorldState.WorldName;
        var eventCount = state.EventHistory.Count;
        var characterCount = state.Characters.Count;
        var intentLine = includeIntent ? $"\n- Intention : {intent.Description}" : string.Empty;
        var progressLine = includeState ? $"\n- Avancement : {eventCount} événements, {characterCount} personnages" : string.Empty;
        var stateSections = includeState
            ? $@"PERSONNAGES PRÉSENTS :
{BuildCharacterContext(state, intent)}

ÉVÉNEMENTS RÉCENTS :
{BuildRecentEventsContext(state)}

"
            : string.Empty;

        var prompt = $@"Tu es un maître conteur qui écrit le récit de « {worldName} ».

CONTEXTE :
- Genre : {genre ?? "Fantasy"}
- Ton : {tone ?? "Atmosphérique et prenant"}{progressLine}{intentLine}

{stateSections}{BuildPreviousNarrativeContext(previousNarrative)}

CONSIGNES D'ÉCRITURE :
- Des détails sensoriels précis (vue, sons, odeurs, toucher)
- Des phrases de longueur et de construction variées
- Les émotions montrées par les gestes et les réactions
- Un ton et une atmosphère constants
- Une tension et un intérêt qui montent
- La voix active de préférence
- Un récit fluide et naturel
- Ni titre ni numéro de page : uniquement le texte du récit
- Une page de 300 à 450 mots, qui se termine sur une phrase complète

Écris une narration prenante qui fait avancer l'histoire, en respectant les faits établis et la cohérence des personnages.";

        // A verbatim string takes the line endings of its source file: on a Windows checkout the
        // header reached the model in CRLF while the rest of the prompt was LF (found by the bench,
        // 30/11/2026).
        return prompt.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// Builds an optimized prompt for character dialogue.
    /// </summary>
    public string BuildOptimizedCharacterPrompt(
        CharacterState character,
        StoryState state,
        NarrativeIntent intent,
        string? characterPersonality = null)
    {
        var knownFacts = character.KnownFacts.TakeLast(5).ToList();

        var prompt = $@"Tu écris les dialogues de {character.Name}.

PROFIL DU PERSONNAGE :
- Nom : {character.Name}
- Personnalité : {characterPersonality ?? "Authentique et constante"}
- État émotionnel : {DetermineEmotionalState(character, state)}
- Faits connus : {knownFacts.Count} informations

CE QUE SAIT {character.Name.ToUpperInvariant()} :
{string.Join("\n", knownFacts.Select((f, i) => $"{i + 1}. {f}"))}

SITUATION :
- Lieu : {GetCharacterLocation(character, state)}
- Intention : {intent.Description}

CONSIGNES DE DIALOGUE :
- Reste fidèle au personnage
- Reflète son état émotionnel
- N'utilise que ce que le personnage sait
- Des répliques naturelles et utiles à la scène
- La personnalité passe par le choix des mots et le rythme
- Pas de longues tirades explicatives

Écris un dialogue authentique qui révèle le personnage tout en faisant avancer la scène.";

        return prompt;
    }

    /// <summary>
    /// Builds an optimized prompt for summary generation.
    /// </summary>
    public string BuildOptimizedSummaryPrompt(
        StoryState state,
        int lastNEvents = 10)
    {
        var recentEvents = state.EventHistory.TakeLast(lastNEvents).ToList();

        var prompt = $@"Résume les événements récents de « {state.WorldState.WorldName} ».

ÉVÉNEMENTS À RÉSUMER ({recentEvents.Count} événements) :
{string.Join("\n", recentEvents.Select((e, i) => $"{i + 1}. {e.GetType().Name} à {e.Timestamp}"))}

EXIGENCES DU RÉSUMÉ :
- Concis mais informatif (2 à 3 phrases au plus)
- Centré sur les développements clés de l'intrigue
- Les actions importantes des personnages
- La progression de l'histoire
- L'ordre chronologique

Écris un résumé clair qui saisit l'essentiel des derniers développements.";

        return prompt;
    }

    /// <summary>
    /// Builds an optimized prompt for consistency checking.
    /// </summary>
    public string BuildOptimizedConsistencyPrompt(
        StoryState state,
        string narrativeToCheck,
        IEnumerable<string> establishedFacts)
    {
        var facts = establishedFacts.Take(10).ToList();

        var prompt = $@"Vérifie la cohérence du récit de « {state.WorldState.WorldName} ».

FAITS ÉTABLIS :
{string.Join("\n", facts.Select((f, i) => $"{i + 1}. {f}"))}

RÉCIT À VÉRIFIER :
{narrativeToCheck}

POINTS À VÉRIFIER :
- Le récit contredit-il un fait établi ?
- Les personnages agissent-ils conformément à leur passé ?
- Les lieux et les objets correspondent-ils aux descriptions précédentes ?
- La chronologie est-elle cohérente ?

Signale les incohérences trouvées, ou confirme la cohérence.";

        return prompt;
    }

    private string BuildCharacterContext(StoryState state, NarrativeIntent intent)
    {
        var relevantCharacters = intent.TargetCharacterIds.Any()
            ? state.Characters.Where(c => intent.TargetCharacterIds.Contains(c.Key))
            : state.Characters.Take(3);

        if (!relevantCharacters.Any())
            return "- Aucun personnage en particulier";

        return string.Join("\n", relevantCharacters.Select(c =>
            $"- {c.Value.Name} : {c.Value.KnownFacts.Count} faits connus, {GetCharacterLocation(c.Value, state)}"));
    }

    private string BuildRecentEventsContext(StoryState state, int count = 5)
    {
        var recentEvents = state.EventHistory.TakeLast(count).ToList();

        if (!recentEvents.Any())
            return "- L'histoire commence à peine";

        return string.Join("\n", recentEvents.Select(e =>
            $"- {e.GetType().Name.Replace("Event", "")} : {e.Timestamp:HH:mm}"));
    }

    private string BuildPreviousNarrativeContext(string? previousNarrative)
    {
        if (string.IsNullOrWhiteSpace(previousNarrative))
            return "";

        var preview = previousNarrative.Length > PreviousNarrativeChars
            ? "..." + previousNarrative.Substring(previousNarrative.Length - PreviousNarrativeChars)
            : previousNarrative;

        return $@"
FIN DE LA PAGE PRÉCÉDENTE (pour la continuité) :
{preview}

Enchaîne naturellement, dans le même style, sans répéter ce passage.";
    }

    private string DetermineEmotionalState(CharacterState character, StoryState state)
    {
        // Simple heuristic based on recent events
        var recentEvents = state.EventHistory.TakeLast(5);
        var hasConflict = recentEvents.Any(e => e.GetType().Name.Contains("Combat") || e.GetType().Name.Contains("Conflict"));
        var hasDiscovery = recentEvents.Any(e => e.GetType().Name.Contains("Discovery"));

        if (hasConflict) return "Tendu et aux aguets";
        if (hasDiscovery) return "Curieux et concentré";
        return "Calme et attentif";
    }

    private string GetCharacterLocation(CharacterState character, StoryState state)
    {
        // Try to determine location from recent events or state
        // Default to "the current scene" if not determinable
        return "dans la scène actuelle";
    }
}
