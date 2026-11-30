namespace Xin.Libs.Results;

public readonly struct Decision
{
    public bool IsAllowed { get; }
    public string? Reason { get; }

    private Decision(bool isAllowed, string? reason)
    {
        IsAllowed = isAllowed;
        Reason = reason;
    }

    public static Decision Allow() => new(true, null);

    public static Decision Deny(string reason) => new(false, reason);

    public bool IsDenied => !IsAllowed;
}
