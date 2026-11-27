using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure.Knowledge;

public sealed record CentralKnowledgeWorkspace(Guid Id, Guid ProjectId, string Branch, string Root)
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
        command.CommandText = "CREATE TABLE IF NOT EXISTS workspaces (id TEXT PRIMARY KEY, project_id TEXT NOT NULL, branch TEXT NOT NULL, UNIQUE(project_id, branch))";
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
        command.CommandText = "SELECT id FROM workspaces WHERE project_id = $project AND branch = $branch";
        var id = Guid.Parse((string)command.ExecuteScalar()!);
        var workspace = new CentralKnowledgeWorkspace(id, projectId, branch, Path.Combine(_directory, id.ToString("D")));
        Initialize(workspace.AsWorkspace().DatabasePath);
        transaction.Commit();
        return workspace;
    }

    public IReadOnlyList<CentralKnowledgeWorkspace> List(Guid projectId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id, branch FROM workspaces WHERE project_id = $project ORDER BY branch";
        command.Parameters.AddWithValue("$project", projectId.ToString("D"));
        using var reader = command.ExecuteReader();
        var result = new List<CentralKnowledgeWorkspace>();
        while (reader.Read())
        {
            var id = Guid.Parse(reader.GetString(0));
            result.Add(new(id, projectId, reader.GetString(1), Path.Combine(_directory, id.ToString("D"))));
        }
        return result;
    }

    public IReadOnlyList<CentralKnowledgeWorkspace> ListAll()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id, project_id, branch FROM workspaces";
        using var reader = command.ExecuteReader();
        var result = new List<CentralKnowledgeWorkspace>();
        while (reader.Read())
        {
            var id = Guid.Parse(reader.GetString(0));
            result.Add(new(id, Guid.Parse(reader.GetString(1)), reader.GetString(2), Path.Combine(_directory, id.ToString("D"))));
        }
        return result;
    }

    public CentralKnowledgeWorkspace? Resolve(Guid projectId, Guid id) => List(projectId).FirstOrDefault(item => item.Id == id);

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false, DefaultTimeout = 30 }.ToString());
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
