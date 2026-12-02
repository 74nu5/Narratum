namespace Narratum.Persistence;

/// <summary>
/// Entité représentant un snapshot de page dans la base de données.
/// Chaque page générée crée un snapshot complet de l'état à ce point.
/// </summary>
public record PageSnapshotEntity
{
    /// <summary>
    /// Identifiant unique du snapshot.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Nom du slot de sauvegarde (histoire parente).
    /// </summary>
    public required string SlotName { get; init; }

    /// <summary>
    /// Index de la page (0 = état initial, 1 = première page générée, etc.).
    /// </summary>
    public required int PageIndex { get; init; }

    /// <summary>
    /// Timestamp de génération de cette page.
    /// </summary>
    public required DateTime GeneratedAt { get; init; }

    /// <summary>
    /// Texte narratif généré pour cette page (null pour page 0 = état initial).
    /// </summary>
    public string? NarrativeText { get; init; }

    /// <summary>
    /// StoryState complet sérialisé en JSON à ce point de l'histoire.
    /// </summary>
    public required string SerializedState { get; init; }

    /// <summary>
    /// Description de l'intention de l'utilisateur (ce qui a été demandé).
    /// </summary>
    public string? IntentDescription { get; init; }

    /// <summary>
    /// Modèle LLM utilisé pour générer cette page.
    /// </summary>
    public string? ModelUsed { get; init; }

    /// <summary>
    /// Genre/Style narratif de l'histoire.
    /// </summary>
    public string? GenreStyle { get; init; }

    /// <summary>
    /// FullPipelineResult sérialisé (mode expert).
    /// </summary>
    public string? SerializedPipelineResult { get; init; }

    /// <summary>
    /// Choix de suite proposés pour cette page (JSON), présentés au joueur.
    /// </summary>
    public string? SerializedChoices { get; init; }

    /// <summary>
    /// Casting structuré (JSON) à ce point de l'histoire : fiches des personnages présents.
    /// </summary>
    public string? SerializedCharacters { get; init; }

    /// <summary>
    /// Secrets (JSON) produits à cette page : informations révélées et cachées.
    /// </summary>
    public string? SerializedSecrets { get; init; }

    /// <summary>
    /// Chemin (URL relative) de l'image générée pour cette page, ou null si aucune.
    /// </summary>
    public string? ImagePath { get; init; }

    /// <summary>
    /// Prompt visuel utilisé pour générer l'image (référence / info-bulle).
    /// </summary>
    public string? ImagePrompt { get; init; }

    /// <summary>
    /// Prompts envoyés aux agents (mode expert).
    /// </summary>
    public string? PromptsSent { get; init; }

    /// <summary>
    /// Résumé de la page en 2 à 3 phrases factuelles, écrit une fois à l'enregistrement (étape 3) :
    /// les chapitres et le résumé global se construisent à partir de lui.
    /// </summary>
    public string? PageSummary { get; init; }

    /// <summary>
    /// Consigne cachée de l'auteur pour cette page (un contexte, une action ou un événement à
    /// intégrer), donnée au narrateur à côté de l'action du joueur ; rejouée si la page est régénérée.
    /// </summary>
    public string? AuthorDirective { get; init; }

    /// <summary>
    /// Nature de la consigne cachée (événement, sujet de la page, saut, contexte permanent) et, pour
    /// un saut, où et quand la page commence (JSON) ; rejouées si la page est régénérée.
    /// </summary>
    public string? SerializedDirective { get; init; }

    /// <summary>
    /// État de la scène à la fin de la page (lot 7) : temps écoulé depuis le début de la partie,
    /// lieu, personnages présents (JSON). Revenir à une page rend sa scène.
    /// </summary>
    public string? SerializedScene { get; init; }

    /// <summary>
    /// Phrases de la page corrigées par l'agent Cohérence (lot 10) : avant, après, raison, et si
    /// l'auteur a annulé la correction (JSON).
    /// </summary>
    public string? SerializedCorrections { get; init; }

    /// <summary>
    /// Output brut LLM avant validation (mode expert).
    /// </summary>
    public string? RawLlmOutput { get; init; }
}
