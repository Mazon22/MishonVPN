namespace VpnClient.Core.Configuration;

public sealed class XrayConfigBuildException : Exception
{
    public XrayConfigBuildException(string message)
        : base(message)
    {
    }

    public XrayConfigBuildException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
