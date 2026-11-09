namespace Xin.Libs.Framework;

public interface IUnitOfWorkExecutionContext
{
    int Depth { get; }
    IDisposable Enter();
}

public sealed class UnitOfWorkExecutionContext : IUnitOfWorkExecutionContext
{
    private readonly AsyncLocal<int> _depth = new();

    public int Depth => _depth.Value;

    public IDisposable Enter()
    {
        var priorDepth = _depth.Value;
        _depth.Value = priorDepth + 1;
        return new Scope(() => _depth.Value = priorDepth);
    }

    private sealed class Scope(Action exit) : IDisposable
    {
        private Action? _exit = exit;

        public void Dispose() => Interlocked.Exchange(ref _exit, null)?.Invoke();
    }
}
