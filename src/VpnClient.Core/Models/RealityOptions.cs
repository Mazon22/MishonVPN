namespace VpnClient.Core.Models;

public sealed record RealityOptions(
    string? Fingerprint,
    string? PublicKey,
    string? ShortId,
    string? SpiderX)
{
    public static RealityOptions None { get; } = new(
        Fingerprint: null,
        PublicKey: null,
        ShortId: null,
        SpiderX: null);

    public bool HasValues =>
        !string.IsNullOrWhiteSpace(Fingerprint)
        || !string.IsNullOrWhiteSpace(PublicKey)
        || !string.IsNullOrWhiteSpace(ShortId)
        || !string.IsNullOrWhiteSpace(SpiderX);

    public string FingerprintDisplay => DisplayOrPlaceholder(Fingerprint);

    public string PublicKeyDisplay => DisplayOrPlaceholder(PublicKey);

    public string MaskedPublicKeyDisplay => MaskValue(PublicKey, prefixLength: 6, suffixLength: 4);

    public string ShortIdDisplay => DisplayOrPlaceholder(ShortId);

    public string MaskedShortIdDisplay => MaskValue(ShortId, prefixLength: 2, suffixLength: 2);

    public string SpiderXDisplay => DisplayOrPlaceholder(SpiderX);

    private static string DisplayOrPlaceholder(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? "(not specified)"
            : value;

    private static string MaskValue(string? value, int prefixLength, int suffixLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "(not specified)";
        }

        if (value.Length <= prefixLength + suffixLength)
        {
            return new string('*', value.Length);
        }

        return $"{value[..prefixLength]}...{value[^suffixLength..]}";
    }
}
