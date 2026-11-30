namespace Xin.Libs.Framework;

public abstract record Event
{
    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
