namespace Narratum.Persistence;

using Microsoft.EntityFrameworkCore;

using Narratum.Core;

/// <summary>EF Core implementation of <see cref="IAppSettingsRepository"/>.</summary>
public sealed class AppSettingsRepository : IAppSettingsRepository
{
    private readonly IDbContextFactory<NarrativumDbContext> _contextFactory;

    public AppSettingsRepository(IDbContextFactory<NarrativumDbContext> contextFactory)
        => this._contextFactory = contextFactory;

    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct);
        return row?.Value;
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await using var db = await this._contextFactory.CreateDbContextAsync(ct);

        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null)
            db.AppSettings.Add(new AppSettingEntity { Key = key, Value = value });
        else
            db.Entry(row).CurrentValues.SetValues(row with { Value = value });

        await db.SaveChangesAsync(ct);
    }
}
