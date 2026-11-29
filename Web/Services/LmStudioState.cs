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
    private readonly SemaphoreSlim _lock = new(1, 1);
    private LmStudioCatalogResult? _last;
    private DateTime _readAt;

    public LmStudioState(ILmStudioCatalog catalog)
        => this._catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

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
