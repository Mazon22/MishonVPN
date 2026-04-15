namespace VpnClient.Core.Models;

public sealed record TunRuntimeFlowOptions(
    string AdapterName,
    int? AdapterInterfaceIndex);
