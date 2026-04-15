namespace VpnClient.Core.Models;

public readonly record struct RuntimeFlowTraffic(
    long UploadBytes,
    long DownloadBytes);
