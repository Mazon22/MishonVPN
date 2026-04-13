namespace VpnClient.Core.Parsing;

public sealed class VpnProfileParseException : Exception
{
    public VpnProfileParseException(string message)
        : base(message)
    {
    }

    public VpnProfileParseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
