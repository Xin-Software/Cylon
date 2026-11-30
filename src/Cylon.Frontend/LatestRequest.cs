namespace Cylon.Frontend;

internal sealed class LatestRequest
{
    private long _version;

    public long Begin() => ++_version;

    public void Invalidate() => ++_version;

    public bool TryApply(long version, Action update)
    {
        if (version != _version)
            return false;

        update();
        return true;
    }
}
