using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure.Knowledge;

public sealed class KnowledgeWorkspaceAccess(string sharedDatabasePath)
{
    public bool NeedsCutover()
    {
        if (!File.Exists(sharedDatabasePath)) return false;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sharedDatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        using var read = db.BeginTransaction(deferred: true);
        command.Transaction = read;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE name='knowledge_documents')";
        if ((long)command.ExecuteScalar()! == 0) return false;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM knowledge_documents)";
        return (long)command.ExecuteScalar()! != 0;
    }
}
