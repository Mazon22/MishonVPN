using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

/// <summary>
/// Higher-level settings operations built on top of <see cref="IAppSettingsStore"/>.
/// Handles profile persistence, UI preferences, and proxy defaults.
/// </summary>
public interface ISettingsService
{
    /// <summary>
    /// Loads settings from disk and returns them.
    /// Returns <see cref="AppSettingsSnapshot.Default"/> on first run.
    /// </summary>
    Task<AppSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the full settings snapshot to disk.
    /// </summary>
    Task SaveAsync(AppSettingsSnapshot settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the current parsed profile (name + VLESS URI) to settings.
    /// </summary>
    Task SaveProfileAsync(
        string? profileName,
        string vlessUri,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the user-editable display name of the saved profile.
    /// </summary>
    Task UpdateProfileNameAsync(
        string newName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears the saved profile from settings.
    /// </summary>
    Task ClearProfileAsync(CancellationToken cancellationToken = default);
}
