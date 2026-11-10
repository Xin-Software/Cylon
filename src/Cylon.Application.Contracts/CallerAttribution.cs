namespace Cylon.Application.Contracts;

public enum AttributionKind
{
    Unknown = 0,
    Human = 10,
    Agent = 20
}

public enum AttributionSource
{
    Unspecified = 0,
    Caller = 10,
    Legacy = 20
}

public sealed record CallerAttribution(
    AttributionKind Kind,
    string? Label,
    AttributionSource Source);
