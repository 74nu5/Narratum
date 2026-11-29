namespace Narratum.Persistence;

using Microsoft.EntityFrameworkCore;

using Narratum.Core;

/// <summary>
/// EF Core implementation of <see cref="IModelProfileRepository"/>, one short-lived context per
/// operation like the other repositories.
/// </summary>
public sealed class ModelProfileRepository : IModelProfileRepository
{
    private readonly IDbContextFactory<NarrativumDbContext> _contextFactory;

    public ModelProfileRepository(IDbContextFactory<NarrativumDbContext> contextFactory)
        => this._contextFactory = contextFactory;

    public async Task<ModelProfile?> GetAsync(string modelId, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var row = await db.ModelProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.ModelId == modelId, ct);
        return row is null ? null : ToModel(row);
    }

    public async Task SaveAsync(ModelProfile profile, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var entity = ToEntity(profile with { UpdatedAt = DateTime.UtcNow });
        var row = await db.ModelProfiles.FirstOrDefaultAsync(p => p.ModelId == profile.ModelId, ct);
        if (row is null)
            db.ModelProfiles.Add(entity);
        else
            db.Entry(row).CurrentValues.SetValues(entity);

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(string modelId, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var row = await db.ModelProfiles.FirstOrDefaultAsync(p => p.ModelId == modelId, ct);
        if (row is null)
            return;

        db.ModelProfiles.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    private static ModelProfileEntity ToEntity(ModelProfile p) => new()
    {
        ModelId = p.ModelId,
        Temperature = p.Temperature,
        TopP = p.TopP,
        TopK = p.TopK,
        RepeatPenalty = p.RepeatPenalty,
        PresencePenalty = p.PresencePenalty,
        FrequencyPenalty = p.FrequencyPenalty,
        MaxTokens = p.MaxTokens,
        Seed = p.Seed,
        UpdatedAt = p.UpdatedAt,
        MinP = p.MinP,
    };

    private static ModelProfile ToModel(ModelProfileEntity e) => new(
        e.ModelId,
        e.Temperature,
        e.TopP,
        e.TopK,
        e.RepeatPenalty,
        e.PresencePenalty,
        e.FrequencyPenalty,
        e.MaxTokens,
        e.Seed,
        e.UpdatedAt,
        e.MinP);
}
