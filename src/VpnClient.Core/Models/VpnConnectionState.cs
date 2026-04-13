namespace VpnClient.Core.Models;

public enum VpnConnectionState
{
    Unknown = 0,
    Disconnected = 1,
    Connecting = 2,
    Connected = 3,
    Disconnecting = 4,
    Error = 5
}
