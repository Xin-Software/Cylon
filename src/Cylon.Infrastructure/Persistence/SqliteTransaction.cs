using Cylon.Domain.WorkItems;
using Microsoft.Data.Sqlite;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteTransaction(SqliteDatabase database) : IDisposable
{
    private readonly Dictionary<object, WorkItem> _savedItems = [];
    private readonly Dictionary<object, string> _savedSnapshots = [];
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public SqliteConnection Connection { get; } = database.Open();
    public Microsoft.Data.Sqlite.SqliteTransaction? Transaction { get; private set; }
    public bool IsActive => Transaction is not null;
    public Error? Failure { get; private set; }

    public void Begin()
    {
        Transaction = Connection.BeginTransaction();
        _savedItems.Clear();
        _savedSnapshots.Clear();
        Failure = null;
    }

    public SqliteCommand Command(string sql)
    {
        var command = Connection.CreateCommand();
        command.Transaction = Transaction;
        command.CommandText = sql;
        return command;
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
        _savedItems.Clear();
        _savedSnapshots.Clear();
        Failure = null;
    }

    public void Dispose()
    {
        End();
        Connection.Dispose();
        Gate.Dispose();
    }
}
