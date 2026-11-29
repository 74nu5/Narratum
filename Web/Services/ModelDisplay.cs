using Narratum.Llm.Azure;
using Narratum.Llm.LmStudio;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// Formatage lisible d'un identifiant de modèle (local Foundry ou <c>azure:*</c>) pour l'UI,
/// afin qu'on sache toujours d'un coup d'œil quel provider et quel modèle sont utilisés.
/// </summary>
public static class ModelDisplay
{
    /// <summary>Icône du provider : ☁️ Azure, 🖥 LM Studio, 💻 Foundry Local, vide si inconnu.</summary>
    public static string Icon(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId) || modelId == "N/A")
            return string.Empty;

        if (LmStudioModelRef.IsLmStudioModel(modelId))
            return "🖥";

        return AzureModelRef.IsAzureModel(modelId) ? "☁️" : "💻";
    }

    /// <summary>
    /// Libellé court pour une ligne serrée (coulisses) : icône du provider et nom du modèle, sans
    /// l'adresse d'un déploiement Azure.
    /// </summary>
    public static string Short(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId) || modelId == "N/A")
            return string.Empty;

        string name;
        if (AzureModelRef.IsAzureModel(modelId))
            (_, name) = AzureModelRef.Parse(modelId);
        else
            name = LmStudioModelRef.IsLmStudioModel(modelId) ? LmStudioModelRef.Parse(modelId) : modelId;

        return $"{Icon(modelId)} {name}";
    }

    /// <summary>
    /// Libellé « provider · modèle » lisible. Pour Azure, décode
    /// <c>azure:{endpoint}::{deployment}</c> ; sinon utilise le libellé du catalogue local.
    /// </summary>
    public static string Badge(string? modelId, IReadOnlyList<ModelOption> catalogue)
    {
        if (string.IsNullOrWhiteSpace(modelId) || modelId == "N/A")
            return "modèle inconnu";

        if (AzureModelRef.IsAzureModel(modelId))
        {
            var (_, deployment) = AzureModelRef.Parse(modelId);
            return $"☁️ {deployment} · Azure (cloud)";
        }

        if (LmStudioModelRef.IsLmStudioModel(modelId))
            return $"🖥 {LmStudioModelRef.Parse(modelId)} · LM Studio";

        // Foundry Local: say so, « local » alone reads like any local server (LM Studio is local too).
        var label = catalogue.FirstOrDefault(m => m.Id == modelId)?.Label ?? modelId;
        return label.StartsWith("💻", StringComparison.Ordinal) ? label : $"💻 {label} · Foundry Local";
    }
}
