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

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
