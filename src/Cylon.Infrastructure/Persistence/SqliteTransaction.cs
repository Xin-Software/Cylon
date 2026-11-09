using Cylon.Domain.WorkItems;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteTransaction : IDisposable
{
    private readonly SqlitePersistenceContext _context;
    private readonly Dictionary<object, WorkItem> _savedItems = [];
    private readonly Dictionary<object, string> _savedSnapshots = [];

    public SqliteTransaction(SqlitePersistenceContext context)
    {
        _context = context;
        _context.Database.OpenConnection();
    }

    public SemaphoreSlim Gate { get; } = new(1, 1);
    public SqlitePersistenceContext Context => _context;
    public IDbContextTransaction? Transaction { get; private set; }
    public bool IsActive => Transaction is not null;
    public Error? Failure { get; private set; }

    public void Begin()
    {
        _context.ChangeTracker.Clear();
        Transaction = _context.Database.BeginTransaction();
        _savedItems.Clear();
        _savedSnapshots.Clear();
        Failure = null;
    }

    public bool TryGetSavedItem(object provenance, out WorkItem? item) =>
        _savedItems.TryGetValue(provenance, out item);

    public void SetSavedItem(object provenance, WorkItem item) =>
        _savedItems[provenance] = WorkItemSnapshot.Copy(item).Value!;

    public void MarkFailed(Error error) => Failure ??= error;

    public string SavedSnapshot(object provenance, string original) =>
        _savedSnapshots.GetValueOrDefault(provenance, original);

    public void SetSavedSnapshot(object provenance, string snapshot) =>
        _savedSnapshots[provenance] = snapshot;

    public void End()
    {
        Transaction?.Dispose();
        Transaction = null;
        _context.ChangeTracker.Clear();
        _savedItems.Clear();
        _savedSnapshots.Clear();
        Failure = null;
    }

    public void Dispose()
    {
        End();
        _context.Database.CloseConnection();
        Gate.Dispose();
    }
}
