namespace VpnClient.App.Models;

public readonly record struct TrafficHistoryPoint(
    DateTimeOffset Timestamp,
    double DownloadBytesPerSecond,
    double UploadBytesPerSecond);
