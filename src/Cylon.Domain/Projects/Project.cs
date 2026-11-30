using System.Text;
using FluentValidation;

namespace Cylon.Domain.Projects;

public sealed class Project : IAggregateRoot
{
    private static readonly ProjectValidator Validator = new();

    private Project(Guid id, string name, string slug)
    {
        Id = id;
        Name = name;
        Slug = slug;
    }

    public Guid Id { get; }
    public string Name { get; }
    public string Slug { get; }

    public static Result<Project> Create(Guid id, string? name)
    {
        var normalizedName = name?.Trim() ?? "";
        return Restore(id, normalizedName, SlugFor(normalizedName));
    }

    public static Result<Project> Restore(Guid id, string name, string slug)
    {
        var project = new Project(id, name, slug);
        var validation = Validator.Validate(project).ToResult();
        return validation.IsFailure ? validation.Error.ToFailureResult<Project>() : project.ToResult();
    }

    private static string SlugFor(string name)
    {
        var builder = new StringBuilder();
        var separator = false;
        foreach (var character in name.ToLowerInvariant())
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (separator && builder.Length > 0) builder.Append('-');
                builder.Append(character);
                separator = false;
            }
            else separator = true;
        }
        return builder.ToString();
    }

    private sealed class ProjectValidator : AbstractValidator<Project>
    {
        public ProjectValidator()
        {
            RuleFor(project => project.Id).NotEmpty();
            RuleFor(project => project.Name).Must(name => !string.IsNullOrWhiteSpace(name) && name == name.Trim())
                .WithMessage("A project requires a nonblank, trimmed name.");
            RuleFor(project => project).Must(project => project.Name is not null && project.Slug is not null
                && project.Slug.Length > 0 && project.Slug == SlugFor(project.Name))
                .WithMessage("A project requires a slug derived from its name.");
        }
    }
}
