using System.Text.Json;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Settings;

public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _settingsFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VpnClient",
        "settings.json");

    public async Task<AppSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_settingsFilePath))
        {
            return AppSettingsSnapshot.Default;
        }

        await using var stream = File.OpenRead(_settingsFilePath);

        return await JsonSerializer.DeserializeAsync<AppSettingsSnapshot>(
                   stream,
                   SerializerOptions,
                   cancellationToken)
               ?? AppSettingsSnapshot.Default;
    }

    public async Task SaveAsync(AppSettingsSnapshot settings, CancellationToken cancellationToken = default)
    {
        var settingsDirectory = Path.GetDirectoryName(_settingsFilePath)
            ?? throw new InvalidOperationException("Settings directory could not be resolved.");

        Directory.CreateDirectory(settingsDirectory);

        await using var stream = File.Create(_settingsFilePath);

        await JsonSerializer.SerializeAsync(
            stream,
            settings,
            SerializerOptions,
            cancellationToken);
    }
}
