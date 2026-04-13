using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Services;

/// <summary>
/// Concrete implementation of <see cref="ISettingsService"/> backed by
/// <see cref="IAppSettingsStore"/>. Keeps a local in-memory copy so
/// callers don't need to reload from disk for every read.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private readonly IAppSettingsStore _store;
    private readonly object _lock = new();
    private AppSettingsSnapshot _current = AppSettingsSnapshot.Default;
    private bool _loaded;

    public SettingsService(IAppSettingsStore store)
    {
        _store = store;
    }

    public async Task<AppSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_loaded)
        {
            lock (_lock)
            {
                return _current;
            }
        }

        var snapshot = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);

        lock (_lock)
        {
            // Double-check: another thread may have loaded while we were awaiting.
            if (!_loaded)
            {
                _current = snapshot;
                _loaded = true;
            }
        }

        return _current;
    }

    public async Task SaveAsync(AppSettingsSnapshot settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _store.SaveAsync(settings, cancellationToken).ConfigureAwait(false);

        lock (_lock)
        {
            _current = settings;
        }
    }

    public async Task SaveProfileAsync(
        string? profileName,
        string vlessUri,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(cancellationToken).ConfigureAwait(false);

        snapshot = snapshot with
        {
            ProfileName = profileName,
            ProfileVlessUri = vlessUri
        };

        await SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateProfileNameAsync(
        string newName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new ArgumentException("Profile name must not be empty.", nameof(newName));
        }

        var snapshot = await LoadAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(snapshot.ProfileVlessUri))
        {
            throw new InvalidOperationException("No profile is saved to rename.");
        }

        snapshot = snapshot with
        {
            ProfileName = newName.Trim()
        };

        await SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearProfileAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(cancellationToken).ConfigureAwait(false);

        snapshot = snapshot with
        {
            ProfileName = null,
            ProfileVlessUri = null
        };

        await SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }
}
