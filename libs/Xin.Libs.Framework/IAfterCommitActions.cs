using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface IAfterCommitActions
{
    void Enqueue(Func<CancellationToken, Task<Result<Unit>>> action);

    void Clear();

    IReadOnlyList<Func<CancellationToken, Task<Result<Unit>>>> Drain();
}

public sealed class AfterCommitActions : IAfterCommitActions
{
    private readonly List<Func<CancellationToken, Task<Result<Unit>>>> _actions = [];

    public void Enqueue(Func<CancellationToken, Task<Result<Unit>>> action) => _actions.Add(action);

    public void Clear() => _actions.Clear();

    public IReadOnlyList<Func<CancellationToken, Task<Result<Unit>>>> Drain()
    {
        var actions = _actions.ToArray();
        _actions.Clear();
        return actions;
    }
}
