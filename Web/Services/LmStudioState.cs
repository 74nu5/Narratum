using Narratum.Llm.Configuration;
using Narratum.Llm.LmStudio;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// What the model menus need from LM Studio: its text models as options — loaded ones first —
/// and, when it can't be reached, a message to show instead of made-up names. Shared across
/// circuits; the catalogue is re-read every few seconds at most, since load states change.
/// </summary>
public sealed class LmStudioState
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);

    private readonly ILmStudioCatalog _catalog;

    // Narratum sends reasoning_effort "none" itself: no need to ask the author to change a setting.
    private readonly bool _reasoningHandled;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private LmStudioCatalogResult? _last;
    private DateTime _readAt;

    public LmStudioState(ILmStudioCatalog catalog, LmStudioConfig? config = null)
    {
        this._catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this._reasoningHandled = config?.DisableReasoning ?? false;
    }

    /// <summary>The catalogue, re-read when older than a few seconds or when asked to.</summary>
    public async Task<LmStudioCatalogResult> GetCatalogAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && this._last is not null && DateTime.UtcNow - this._readAt < CacheDuration)
            return this._last;

        await this._lock.WaitAsync(ct);
        try
        {
            if (refresh || this._last is null || DateTime.UtcNow - this._readAt >= CacheDuration)
            {
                this._last = await this._catalog.GetModelsAsync(ct);
                this._readAt = DateTime.UtcNow;
            }

            return this._last;
        }
        finally
        {
            this._lock.Release();
        }
    }

    /// <summary>LM Studio's text models as menu options: loaded first, then by name.</summary>
    public async Task<IReadOnlyList<ModelOption>> GetModelOptionsAsync(CancellationToken ct = default)
    {
        var catalog = await this.GetCatalogAsync(ct: ct);
        return
        [
            .. catalog.Models
                .Where(m => m.IsTextModel)
                .OrderByDescending(m => m.IsLoaded == true)
                .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(m => new ModelOption(LmStudioModelRef.Compose(m.Key), Label(m))),
        ];
    }

    /// <summary>The catalogue entry behind a menu id, from the last read.</summary>
    public LmStudioModel? Find(string? modelId)
    {
        if (!LmStudioModelRef.IsLmStudioModel(modelId) || this._last is null)
            return null;

        var key = LmStudioModelRef.Parse(modelId!);
        return this._last.Models.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The writer's context: its prompt is short (bible, summary, end of the last page).</summary>
    public const int WriterContextLength = 8192;

    /// <summary>
    /// The analyst's context, larger than the writer's: until the context budget of step 3, the
    /// summary agent reads the whole story. On the CPU, RAM is plentiful.
    /// </summary>
    public const int AnalystContextLength = 16384;

    /// <summary>
    /// What to fix in LM Studio for this writer and analyst (decision D6), from the last catalogue
    /// read. Models outside LM Studio, or a server that doesn't report load states, give nothing.
    /// </summary>
    /// <param name="writerId">The writer's menu id.</param>
    /// <param name="analystId">The analyst's menu id; null or empty when the writer analyses too.</param>
    public IReadOnlyList<LmStudioAdvice> Check(string? writerId, string? analystId)
    {
        var advice = new List<LmStudioAdvice>();
        var writer = this.Find(writerId);
        var analyst = string.IsNullOrWhiteSpace(analystId) ? null : this.Find(analystId);
        var analystIsWriter = analyst is not null && writer is not null
            && string.Equals(analyst.Key, writer.Key, StringComparison.OrdinalIgnoreCase);

        if (writer is { IsLoaded: false })
        {
            advice.Add(new LmStudioAdvice(
                "L'écrivain n'est pas chargé : LM Studio le chargera à la demande, et en chassera un autre "
                + "modèle chargé ainsi. Charge-le une fois, sur le GPU :",
                LoadCommand(writer.Key, onGpu: true, WriterContextLength)));
        }

        if (analyst is { IsLoaded: false } && !analystIsWriter)
        {
            advice.Add(new LmStudioAdvice(
                "L'analyste n'est pas chargé : chargé à la demande, il chasserait l'écrivain deux fois par page. "
                + "Charge-le une fois, sur le CPU :",
                LoadCommand(analyst.Key, onGpu: false, AnalystContextLength)));
        }

        foreach (var (model, role) in new[] { (writer, "L'écrivain"), (analystIsWriter ? null : analyst, "L'analyste") })
        {
            if (model is { IsLoadedUnderAlias: true })
            {
                advice.Add(new LmStudioAdvice(
                    $"{role} est chargé sous l'alias « {model.LoadedIdentifier} » : Narratum envoie la clé du modèle, "
                    + "et LM Studio pourrait en charger une seconde copie. Décharge-le, puis recharge-le sans --identifier "
                    + "(la commande s'affichera après « Revérifier ») :",
                    $"lms unload {model.LoadedIdentifier}"));
            }

            if (model is { ReasonsByDefault: true } && !this._reasoningHandled)
            {
                advice.Add(new LmStudioAdvice(
                    $"{role} ({model.DisplayName}) raisonne par défaut : coupe son raisonnement dans LM Studio "
                    + "(réglages du modèle), sinon chaque appel s'allonge pour rien."));
            }
        }

        return advice;
    }

    /// <summary>« lms load cydonia-24b-v4.3 --gpu max --context-length 8192 ».</summary>
    public static string LoadCommand(string key, bool onGpu, int contextLength)
        => $"lms load {key} --gpu {(onGpu ? "max" : "off")} --context-length {contextLength}";

    /// <summary>« 🖥 Cydonia 24B v4.3 · 24B · Q4_K_M · ● chargé ».</summary>
    public static string Label(LmStudioModel model)
    {
        var parts = new List<string> { $"🖥 {model.DisplayName}" };
        if (!string.IsNullOrWhiteSpace(model.ParamsString))
            parts.Add(model.ParamsString!);
        if (!string.IsNullOrWhiteSpace(model.Quantization))
            parts.Add(model.Quantization!);

        parts.Add(model.IsLoaded switch
        {
            true => model.LoadedContextLength is { } context ? $"● chargé ({context} tokens)" : "● chargé",
            false => "○ à la demande",
            null => "LM Studio",
        });

        return string.Join(" · ", parts);
    }
}
