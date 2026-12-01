namespace IptvPlayer.Core.Xtream;

public enum XtreamErrorKind
{
    InvalidCredentials,
    AccessDenied,
    NotXtream,
    Network,
    Timeout,
    ServerError,
}

/// <summary>An API failure. <see cref="Exception.Message"/> is written for the user, in Portuguese.</summary>
public sealed class XtreamException(XtreamErrorKind kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public XtreamErrorKind Kind { get; } = kind;
}
