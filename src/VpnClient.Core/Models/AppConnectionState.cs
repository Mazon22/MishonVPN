namespace VpnClient.Core.Models;

public enum AppConnectionState
{
    Idle = 0,
    ProfileReady = 1,
    InvalidProfile = 2,
    Connecting = 3,
    Connected = 4,
    Disconnecting = 5
}
