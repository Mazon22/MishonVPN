using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IVpnProfileParser
{
    VpnProfile Parse(string rawProfileContent);

    VpnProfileParseResult TryParse(string rawProfileContent);
}
