namespace Narratum.Orchestration.Llm;

/// <summary>
/// Compteur de tokens d'un appel (ou de plusieurs, s'il y a eu des tentatives), rempli par le
/// client LLM quand la requête en porte un dans ses métadonnées. Il sert à afficher, en mode
/// expert, la vitesse de chaque agent : simple réponse, sortie structurée ou flux.
/// </summary>
public sealed class LlmUsage
{
    /// <summary>Clé de métadonnée sous laquelle une requête transporte son compteur.</summary>
    public const string MetadataKey = "llm.usage";

    private int _promptTokens;
    private int _completionTokens;
    private int _reports;

    /// <summary>Tokens lus (prompt), toutes tentatives confondues.</summary>
    public int PromptTokens => Volatile.Read(ref _promptTokens);

    /// <summary>Tokens générés, toutes tentatives confondues (raisonnement compris).</summary>
    public int CompletionTokens => Volatile.Read(ref _completionTokens);

    /// <summary>Vrai dès que le serveur a donné un comptage.</summary>
    public bool HasData => Volatile.Read(ref _reports) > 0;

    /// <summary>Ajoute le comptage d'une réponse ; un comptage vide (serveur muet) est ignoré.</summary>
    public void Add(int promptTokens, int completionTokens)
    {
        if (promptTokens <= 0 && completionTokens <= 0)
            return;

        Interlocked.Add(ref _promptTokens, Math.Max(0, promptTokens));
        Interlocked.Add(ref _completionTokens, Math.Max(0, completionTokens));
        Interlocked.Increment(ref _reports);
    }

    /// <summary>Reporte un comptage dans le compteur de la requête, s'il y en a un.</summary>
    public static void Record(LlmRequest request, long? promptTokens, long? completionTokens)
    {
        if (request.Metadata.TryGetValue(MetadataKey, out var value) && value is LlmUsage usage)
            usage.Add((int)(promptTokens ?? 0), (int)(completionTokens ?? 0));
    }
}
