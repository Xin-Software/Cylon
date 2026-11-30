namespace Cylon.Domain;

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

public sealed record CallerAttribution
{
    private CallerAttribution(AttributionKind kind, string? label, AttributionSource source)
    {
        Kind = kind;
        Label = label;
        Source = source;
    }

    public AttributionKind Kind { get; }
    public string? Label { get; }
    public AttributionSource Source { get; }

    public static Result<CallerAttribution> CreateCaller(AttributionKind kind, string? label)
    {
        if (kind is not (AttributionKind.Human or AttributionKind.Agent))
            return Error.Validation("Caller attribution must declare Human or Agent.")
                .ToFailureResult<CallerAttribution>();

        if (label is not null && string.IsNullOrWhiteSpace(label))
            return Error.Validation("A caller attribution label must not be blank.")
                .ToFailureResult<CallerAttribution>();

        return new CallerAttribution(kind, label, AttributionSource.Caller).ToResult();
    }

    public static Result<CallerAttribution> CreateLegacy(AttributionKind kind, string? label)
    {
        if (!Enum.IsDefined(kind))
            return Error.Validation("Legacy attribution must declare a defined kind.")
                .ToFailureResult<CallerAttribution>();

        if (label is not null && string.IsNullOrWhiteSpace(label))
            return Error.Validation("A legacy attribution label must not be blank.")
                .ToFailureResult<CallerAttribution>();

        if (kind == AttributionKind.Unknown && label is not null)
            return Error.Validation("Unknown legacy attribution cannot include a label.")
                .ToFailureResult<CallerAttribution>();

        return new CallerAttribution(kind, label, AttributionSource.Legacy).ToResult();
    }

    public static CallerAttribution UnknownLegacy() =>
        new(AttributionKind.Unknown, null, AttributionSource.Legacy);
}
