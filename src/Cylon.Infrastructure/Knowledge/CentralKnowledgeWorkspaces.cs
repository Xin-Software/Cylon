using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure.Knowledge;

public sealed record CentralKnowledgeWorkspace(Guid Id, Guid ProjectId, string Branch, string Root, DateTimeOffset? LastSynchronizedAt)
{
    public KnowledgeWorkspace AsWorkspace() => new(Id, Root, Branch);
}

public sealed class CentralKnowledgeWorkspaces
{
    private readonly string _path;
    private readonly string _directory;

    public CentralKnowledgeWorkspaces(string databasePath)
    {
        _path = Path.GetFullPath(databasePath) + ".workspaces.sqlite";
        _directory = Path.GetFullPath(databasePath) + ".workspaces";
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS workspaces (
                id TEXT PRIMARY KEY, project_id TEXT NOT NULL, branch TEXT NOT NULL, UNIQUE(project_id, branch));
            CREATE TABLE IF NOT EXISTS workspace_synchronization (
                workspace_id TEXT PRIMARY KEY REFERENCES workspaces(id), completed_at TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
    }

    public CentralKnowledgeWorkspace Register(Guid projectId, string branch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO workspaces(id, project_id, branch) VALUES ($id, $project, $branch) ON CONFLICT(project_id, branch) DO NOTHING";
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$project", projectId.ToString("D"));
        command.Parameters.AddWithValue("$branch", branch);
        command.ExecuteNonQuery();
        command.CommandText = """
            SELECT id, project_id, branch, completed_at FROM workspaces
            LEFT JOIN workspace_synchronization ON workspace_id = id
            WHERE project_id = $project AND branch = $branch
            """;
        using var reader = command.ExecuteReader();
        reader.Read();
        var workspace = ReadWorkspace(reader);
        reader.Close();
        Initialize(workspace.AsWorkspace().DatabasePath);
        transaction.Commit();
        return workspace;
    }

    public IReadOnlyList<CentralKnowledgeWorkspace> List(Guid projectId) =>
        ReadWorkspaces("WHERE project_id = $project ORDER BY branch", projectId);

    public IReadOnlyList<CentralKnowledgeWorkspace> ListAll() => ReadWorkspaces("", null);

    public void RecordSynchronization(Guid workspaceId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO workspace_synchronization(workspace_id, completed_at) VALUES ($workspace, $completed)
            ON CONFLICT(workspace_id) DO UPDATE SET completed_at = MAX(completed_at, excluded.completed_at)
            """;
        command.Parameters.AddWithValue("$workspace", workspaceId.ToString("D"));
        command.Parameters.AddWithValue("$completed", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    private IReadOnlyList<CentralKnowledgeWorkspace> ReadWorkspaces(string filter, Guid? projectId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT id, project_id, branch, completed_at FROM workspaces
            LEFT JOIN workspace_synchronization ON workspace_id = id
            """ + " " + filter;
        if (projectId is { } project)
            command.Parameters.AddWithValue("$project", project.ToString("D"));
        using var reader = command.ExecuteReader();
        var result = new List<CentralKnowledgeWorkspace>();
        while (reader.Read())
            result.Add(ReadWorkspace(reader));
        return result;
    }

    private CentralKnowledgeWorkspace ReadWorkspace(SqliteDataReader reader)
    {
        var id = Guid.Parse(reader.GetString(0));
        return new(id, Guid.Parse(reader.GetString(1)), reader.GetString(2), Path.Combine(_directory, id.ToString("D")),
            reader.IsDBNull(3) ? null : DateTimeOffset.Parse(reader.GetString(3), System.Globalization.CultureInfo.InvariantCulture));
    }

    public CentralKnowledgeWorkspace? Resolve(Guid projectId, Guid id) => List(projectId).FirstOrDefault(item => item.Id == id);

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false, DefaultTimeout = 30, ForeignKeys = true }.ToString());
        db.Open();
        return db;
    }

    private static void Initialize(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 30 }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(command.ExecuteScalar()) == 0)
        {
            command.CommandText = SqliteDatabase.WorkspaceSchemaSql;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
