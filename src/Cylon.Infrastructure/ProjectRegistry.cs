using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure;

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

    public Project Create(string name, string slug)
    {
        var project = new Project(Guid.NewGuid(), name, slug);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects (id, name, slug) VALUES ($id, $name, $slug)";
        command.Parameters.AddWithValue("$id", project.Id.ToString("D"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$slug", slug);
        command.ExecuteNonQuery();
        return project;
    }

    public Project? Rename(Guid id, string name, string slug)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE projects SET name = $name, slug = $slug WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$slug", slug);
        return command.ExecuteNonQuery() == 0 ? null : new Project(id, name, slug);
    }

    public IReadOnlyList<Project> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, slug FROM projects ORDER BY name, id";
        using var reader = command.ExecuteReader();
        var projects = new List<Project>();
        while (reader.Read())
            projects.Add(new Project(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2)));
        return projects;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public sealed record Project(Guid Id, string Name, string Slug);
}
