using Cylon.Domain.Projects;
using Microsoft.Data.Sqlite;
using Xin.Libs.Results;

namespace Cylon.Infrastructure;

public sealed record ProjectSlugConflictError() : Error("The project slug is already in use.");

public sealed class ProjectRegistry
{
    private readonly string _connectionString;

    public ProjectRegistry(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 30 }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS projects (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                slug TEXT NOT NULL UNIQUE
            );
            CREATE TABLE IF NOT EXISTS checkout_links (
                common_directory TEXT PRIMARY KEY,
                project_id TEXT NOT NULL REFERENCES projects(id)
            )
            """;
        command.ExecuteNonQuery();
    }

    public Result<Project> Create(string? name) => Write(Project.Create(Guid.NewGuid(), name), false);

    public Result<Project> Rename(Guid id, string? name) => Write(Project.Create(id, name), true);

    private Result<Project> Write(Result<Project> candidate, bool rename)
    {
        if (candidate.IsFailure)
            return candidate;
        var project = candidate.Value!;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = rename
            ? "UPDATE projects SET name = $name, slug = $slug WHERE id = $id"
            : "INSERT INTO projects (id, name, slug) VALUES ($id, $name, $slug)";
        command.Parameters.AddWithValue("$id", project.Id.ToString("D"));
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue("$slug", project.Slug);
        try
        {
            if (command.ExecuteNonQuery() == 0)
                return Result<Project>.Failure(NotFoundError.WithId("Project", project.Id.ToString("D")));
            return Result<Project>.Success(project);
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067)
        {
            return Result<Project>.Failure(new ProjectSlugConflictError());
        }
    }

    public Result<Project> RegisterCheckout(string? name, string commonDirectory)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var lookup = connection.CreateCommand();
        lookup.Transaction = transaction;
        lookup.CommandText = "SELECT p.id, p.name, p.slug FROM projects p JOIN checkout_links c ON c.project_id = p.id WHERE c.common_directory = $path";
        lookup.Parameters.AddWithValue("$path", commonDirectory);
        using (var reader = lookup.ExecuteReader())
        {
            if (reader.Read()) return Project.Restore(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2));
        }
        var candidate = Project.Create(Guid.NewGuid(), name);
        if (candidate.IsFailure) return candidate;
        var project = candidate.Value!;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO projects (id, name, slug) VALUES ($id, $name, $slug); INSERT INTO checkout_links (common_directory, project_id) VALUES ($path, $id)";
        command.Parameters.AddWithValue("$id", project.Id.ToString("D"));
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue("$slug", project.Slug);
        command.Parameters.AddWithValue("$path", commonDirectory);
        try
        {
            command.ExecuteNonQuery();
            transaction.Commit();
            return candidate;
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067)
        {
            return Result<Project>.Failure(new ProjectSlugConflictError());
        }
    }

    public bool Unregister(Guid id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM checkout_links WHERE project_id = $id; DELETE FROM projects WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        var deleted = command.ExecuteNonQuery() > 0;
        transaction.Commit();
        return deleted;
    }

    public IReadOnlyList<Project> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, slug FROM projects ORDER BY name, id";
        using var reader = command.ExecuteReader();
        var projects = new List<Project>();
        while (reader.Read())
        {
            var project = Project.Restore(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2));
            if (project.IsFailure)
                throw new InvalidDataException($"Invalid stored project: {project.Error!.Message}");
            projects.Add(project.Value!);
        }
        return projects;
    }

    public CheckoutLink? FindCheckout(string commonDirectory)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT project_id FROM checkout_links WHERE common_directory = $path";
        command.Parameters.AddWithValue("$path", commonDirectory);
        return command.ExecuteScalar() is string id ? new CheckoutLink(Guid.Parse(id), commonDirectory) : null;
    }

    public bool LinkCheckout(Guid projectId, string commonDirectory)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO checkout_links (common_directory, project_id)
            SELECT $path, id FROM projects WHERE id = $id
            ON CONFLICT(common_directory) DO NOTHING
            """;
        command.Parameters.AddWithValue("$path", commonDirectory);
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        command.ExecuteNonQuery();
        return FindCheckout(commonDirectory)?.ProjectId == projectId;
    }

    public IReadOnlyList<CheckoutLink> ListCheckouts(Guid projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT common_directory FROM checkout_links WHERE project_id = $id ORDER BY common_directory";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        using var reader = command.ExecuteReader();
        var links = new List<CheckoutLink>();
        while (reader.Read()) links.Add(new CheckoutLink(projectId, reader.GetString(0)));
        return links;
    }

    public string MoveCheckout(Guid projectId, string oldPath, string newPath)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE checkout_links SET common_directory = $new WHERE project_id = $id AND common_directory = $old";
        command.Parameters.AddWithValue("$id", projectId.ToString("D"));
        command.Parameters.AddWithValue("$old", oldPath);
        command.Parameters.AddWithValue("$new", newPath);
        try { return command.ExecuteNonQuery() == 1 ? "ok" : "not_found"; }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19) { return "conflict"; }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}

public sealed record CheckoutLink(Guid ProjectId, string CommonDirectory);
