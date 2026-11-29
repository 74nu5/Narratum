namespace Narratum.Core;

/// <summary>
/// Application-wide settings, as plain key/value pairs: the last writer model used (decision D4)
/// today, the chapter lengths of the Paramètres page tomorrow.
/// </summary>
public interface IAppSettingsRepository
{
    /// <summary>The value of a setting, or null when it was never set.</summary>
    Task<string?> GetAsync(string key, CancellationToken ct = default);

    /// <summary>Creates or replaces a setting.</summary>
    Task SetAsync(string key, string value, CancellationToken ct = default);
}
