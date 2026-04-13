namespace VpnClient.Core.Models;

public sealed record VpnProfileParseResult(
    bool IsSuccess,
    VpnProfile? Profile,
    string? ErrorMessage)
{
    public static VpnProfileParseResult Success(VpnProfile profile) =>
        new(
            IsSuccess: true,
            Profile: profile,
            ErrorMessage: null);

    public static VpnProfileParseResult Failure(string errorMessage) =>
        new(
            IsSuccess: false,
            Profile: null,
            ErrorMessage: errorMessage);
}
