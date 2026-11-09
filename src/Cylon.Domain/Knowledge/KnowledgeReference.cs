namespace Cylon.Domain.Knowledge;

public enum KnowledgeReferenceKind
{
    Concept = 10,
    RepositorySource = 20,
    ExternalResource = 30
}

public readonly record struct KnowledgeReference
{
    private KnowledgeReference(KnowledgeReferenceKind kind, string value)
    {
        Kind = kind;
        Value = value;
    }

    public KnowledgeReferenceKind Kind { get; }
    public string Value { get; }

    public static Result<KnowledgeReference> Concept(string path) =>
        CreateBundlePath(path, KnowledgeDocumentKind.Concept);

    public static Result<KnowledgeReference> Index(string path) =>
        CreateBundlePath(path, KnowledgeDocumentKind.Index);

    public static Result<KnowledgeReference> Log(string path) =>
        CreateBundlePath(path, KnowledgeDocumentKind.Log);

    public static Result<KnowledgeReference> RepositorySource(string path) =>
        IsValidPath(path)
            ? new KnowledgeReference(KnowledgeReferenceKind.RepositorySource, path).ToResult()
            : Error.Validation("A repository source reference must be a relative repository path.")
                .ToFailureResult<KnowledgeReference>();

    public static Result<KnowledgeReference> External(string resource) =>
        !string.IsNullOrWhiteSpace(resource)
            && Uri.TryCreate(resource, UriKind.Absolute, out var uri)
            && uri.IsAbsoluteUri
                ? new KnowledgeReference(KnowledgeReferenceKind.ExternalResource, resource).ToResult()
                : Error.Validation("An external knowledge reference must be an absolute resource URI.")
                    .ToFailureResult<KnowledgeReference>();

    internal bool IsValid =>
        Enum.IsDefined(Kind)
        && !string.IsNullOrWhiteSpace(Value)
        && (Kind == KnowledgeReferenceKind.ExternalResource
            ? Uri.TryCreate(Value, UriKind.Absolute, out var uri) && uri.IsAbsoluteUri
            : IsValidPath(Value));

    internal bool IsValidForDocumentKind(KnowledgeDocumentKind kind) =>
        IsValid && (kind switch
        {
            KnowledgeDocumentKind.Concept =>
                Kind == KnowledgeReferenceKind.Concept
                && !IsReservedPath(Value)
                && !Value.EndsWith(".md", StringComparison.OrdinalIgnoreCase),
            KnowledgeDocumentKind.Index =>
                Kind == KnowledgeReferenceKind.Concept
                && HasFinalName(Value, "index")
                && !Value.EndsWith(".md", StringComparison.OrdinalIgnoreCase),
            KnowledgeDocumentKind.Log =>
                Kind == KnowledgeReferenceKind.Concept
                && HasFinalName(Value, "log")
                && !Value.EndsWith(".md", StringComparison.OrdinalIgnoreCase),
            KnowledgeDocumentKind.Source => Kind == KnowledgeReferenceKind.RepositorySource,
            _ => false
        });

    public override string ToString() => $"{Namespace(Kind)}:{Value}";

    internal static string Namespace(KnowledgeReferenceKind kind) => kind switch
    {
        KnowledgeReferenceKind.Concept => "concept",
        KnowledgeReferenceKind.RepositorySource => "source",
        KnowledgeReferenceKind.ExternalResource => "external",
        _ => "invalid"
    };

    private static Result<KnowledgeReference> CreateBundlePath(
        string path,
        KnowledgeDocumentKind kind)
    {
        var reserved = kind switch
        {
            KnowledgeDocumentKind.Concept => IsReservedPath(path),
            KnowledgeDocumentKind.Index => !HasFinalName(path, "index"),
            KnowledgeDocumentKind.Log => !HasFinalName(path, "log"),
            _ => true
        };

        return IsValidPath(path)
                && !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                && !reserved
            ? new KnowledgeReference(KnowledgeReferenceKind.Concept, path).ToResult()
            : Error.Validation("A knowledge bundle path is invalid for its document kind.")
                .ToFailureResult<KnowledgeReference>();
    }

    private static bool IsValidPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith('/')
            || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
            || path.Contains('\\'))
            return false;

        return path.Split('/').All(segment => segment.Length > 0 && segment is not "." and not "..");
    }

    private static bool IsReservedPath(string path) =>
        HasFinalName(path, "index") || HasFinalName(path, "log");

    private static bool HasFinalName(string path, string name) =>
        path?.Split('/').LastOrDefault()?.Equals(name, StringComparison.OrdinalIgnoreCase) == true;
}
