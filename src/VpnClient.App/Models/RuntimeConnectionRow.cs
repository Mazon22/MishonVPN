using CommunityToolkit.Mvvm.ComponentModel;

namespace VpnClient.App.Models;

public sealed partial class RuntimeConnectionRow : ObservableObject
{
    [ObservableProperty]
    private string destination = "-";

    [ObservableProperty]
    private string processName = "-";

    [ObservableProperty]
    private string protocol = "-";

    [ObservableProperty]
    private string outbound = "-";

    [ObservableProperty]
    private string trafficText = "--";

    internal DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.MinValue;
}
