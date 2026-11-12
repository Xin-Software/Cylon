using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Buffers.Binary;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Domain.Knowledge;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Xin.Libs.Results;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Cylon.Infrastructure.Knowledge;

internal sealed class KnowledgeBundleReader : IKnowledgeBundleReader
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseYamlFrontMatter().UsePreciseSourceLocation().Build();
    private static readonly Regex FootnoteSource = new(@"^\[\^[^\]]+\]:\s*([^\s`]\S*)", RegexOptions.Compiled);

    public Result<ParsedKnowledgeBundle> Parse(KnowledgeBundleSubmission submission, KnowledgeImportOptions options)
    {
        Result<ParsedKnowledgeBundle> Invalid(string message) =>
            Error.Validation(message).ToFailureResult<ParsedKnowledgeBundle>();
        if (submission is null || submission.SubmissionId == Guid.Empty || submission.BundleRoot is null
            || submission.Documents is null || submission.Documents.Length == 0
            || submission.Documents.Length > options.MaxDocuments)
            return Invalid("A submission ID, bundle root, and bounded nonempty document list are required.");
        var root = submission.BundleRoot.TrimEnd('/');
        if (!ValidSubmittedPath(root) || Encoding.UTF8.GetByteCount(root) > options.MaxPathBytes)
            return Invalid("The bundle root must be a bounded repository-relative path.");
        try
        {
            var utf8 = new UTF8Encoding(false, true);
            utf8.GetByteCount(root);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Append(string value)
            {
                var bytes = utf8.GetBytes(value);
                Span<byte> length = stackalloc byte[8];
                BinaryPrimitives.WriteInt64BigEndian(length, bytes.LongLength);
                hash.AppendData(length);
                hash.AppendData(bytes);
            }
            Append("cylon-knowledge-bundle-v1");
            Append(root);
            var documents = new List<KnowledgeImportDocument>();
            var references = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (var item in submission.Documents.OrderBy(item => item?.Path, StringComparer.Ordinal))
            {
                if (item is null || !ValidSubmittedPath(item.Path)
                    || utf8.GetByteCount(item.Path) > options.MaxPathBytes
                    || !item.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || item.Content is null)
                    return Invalid("Each document requires a bounded relative Markdown path and content.");
                var bytes = utf8.GetBytes(item.Content);
                total += bytes.Length;
                if (bytes.Length > options.MaxDocumentBytes || total > options.MaxContentBytes)
                    return Invalid("The submitted Markdown exceeds the configured content limits.");
                var path = item.Path[..^3];
                var kind = Path.GetFileName(path).ToLowerInvariant() switch
                {
                    "index" => KnowledgeDocumentKind.Index,
                    "log" => KnowledgeDocumentKind.Log,
                    _ => KnowledgeDocumentKind.Concept
                };
                var reference = $"concept:{path}";
                if (!references.Add(reference))
                    return Invalid("A submission cannot contain duplicate document references.");
                if (!TryReadFrontmatter(item.Content, out var frontmatter))
                    return Invalid($"Knowledge document '{item.Path}' has malformed frontmatter.");
                var yaml = new YamlStream();
                yaml.Load(new StringReader(frontmatter));
                if (yaml.Documents.Count > 1 || (yaml.Documents.Count == 1
                    && yaml.Documents[0].RootNode is not YamlMappingNode))
                    return Invalid("Frontmatter must contain one YAML mapping.");
                var active = new HashSet<YamlNode>(ReferenceEqualityComparer.Instance);
                var expandedBytes = 0L;
                object? ConvertNode(YamlNode node, int depth = 0)
                {
                    if (depth > 64 || !active.Add(node))
                        throw new ArgumentException("YAML metadata must be finite and bounded.");
                    expandedBytes += node is YamlScalarNode scalarNode ? utf8.GetByteCount(scalarNode.Value ?? "") : 1;
                    if (expandedBytes > options.MaxContentBytes)
                        throw new ArgumentException("Expanded YAML metadata exceeds the content limit.");
                    var value = node switch
                    {
                        YamlMappingNode mapping => (object)mapping.Children.ToDictionary(
                            pair => ((YamlScalarNode)pair.Key).Value!,
                            pair => ConvertNode(pair.Value, depth + 1), StringComparer.Ordinal),
                        YamlSequenceNode sequence => sequence.Children.Select(child => ConvertNode(child, depth + 1)).ToArray(),
                        YamlScalarNode scalar => ScalarValue(scalar),
                        _ => null
                    };
                    active.Remove(node);
                    return value;
                }
                var metadata = yaml.Documents.Count == 0 ? new Dictionary<string, object?>()
                    : (Dictionary<string, object?>)ConvertNode(yaml.Documents[0].RootNode)!;
                string? Scalar(string key) => metadata.GetValueOrDefault(key) as string;
                if (metadata.TryGetValue("type", out var declaredType) && declaredType is not string
                    || metadata.TryGetValue("lifecycle", out var declaredLifecycle) && declaredLifecycle is not string)
                    return Invalid("The knowledge document type and lifecycle must be scalar strings.");
                var lifecycle = Scalar("lifecycle") ?? "Stable";
                if (!Enum.TryParse<KnowledgeDocumentLifecycle>(lifecycle, true, out var parsedLifecycle)
                    || !Enum.IsDefined(parsedLifecycle))
                    return Invalid("The knowledge document lifecycle is invalid.");
                var tags = metadata.GetValueOrDefault("tags") is object?[] values
                    ? string.Join(' ', values) : Scalar("tags") ?? "";
                var type = kind == KnowledgeDocumentKind.Concept ? Scalar("type") ?? "Concept" : Scalar("type");
                if (type is not null && string.IsNullOrWhiteSpace(type))
                    return Invalid("The knowledge document type must not be empty.");
                var domainReference = kind switch
                {
                    KnowledgeDocumentKind.Index => KnowledgeReference.Index(path),
                    KnowledgeDocumentKind.Log => KnowledgeReference.Log(path),
                    _ => KnowledgeReference.Concept(path)
                };
                if (!domainReference.IsSuccess)
                    return Invalid(domainReference.Error!.Message);
                metadata.TryAdd("rawFrontmatter", frontmatter);
                documents.Add(new(reference, kind.ToString(), item.Content, JsonSerializer.Serialize(metadata),
                    frontmatter, type, parsedLifecycle.ToString(),
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    Scalar("title") ?? Path.GetFileName(path), Scalar("description") ?? "", tags, SourcePath: item.Path));
                Append(item.Path);
                Append(item.Content);
            }
            // A virtual repository root resolves references without accessing the file system.
            var repositoryRoot = Path.Combine(Path.DirectorySeparatorChar.ToString(), "__cylon_repository__");
            var virtualRoot = Path.Combine(repositoryRoot, root);
            var edges = new List<KnowledgeImportEdge>();
            foreach (var document in documents)
            {
                var projection = ProjectEdges(virtualRoot, document, references.ToArray(), repositoryRoot);
                if (!projection.IsSuccessGetValue(out var projected))
                    return Invalid($"Knowledge document '{document.SourcePath}' has invalid relationships: {projection.Error!.Message}");
                edges.AddRange(projected);
            }
            return new ParsedKnowledgeBundle(root, $"v1:{Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()}",
                total, new(documents.ToArray(), edges.Distinct().ToArray())).ToResult();
        }
        catch (Exception exception) when (exception is EncoderFallbackException or YamlException
            or ArgumentException or InvalidCastException)
        {
            return Invalid("The submitted bundle contains invalid UTF-8, paths, or YAML metadata.");
        }
    }

    private static object? ScalarValue(YamlScalarNode scalar)
    {
        var value = scalar.Value;
        if (scalar.Style != ScalarStyle.Plain)
            return value;
        if (value is null or "" or "~" or "null" or "Null" or "NULL")
            return null;
        if (bool.TryParse(value, out var boolean))
            return boolean;
        if (long.TryParse(value, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var integer))
            return integer;
        if (decimal.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number))
            return number;
        return value;
    }

    private static bool ValidSubmittedPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && !path.Contains('\\')
        && !path.Any(character => char.IsControl(character) || character is ':' or '?' or '#' or '%')
        && path.Split('/').All(segment => segment.Length > 0 && segment is not "." and not "..");

    public Result<KnowledgeImportEdge[]> ProjectEdges(
        string bundlePath,
        KnowledgeImportDocument document,
        IReadOnlyCollection<string> knownReferences,
        string? repositoryRoot = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(bundlePath) || document.Owner != "concept"
                || !document.Reference.StartsWith("concept:", StringComparison.Ordinal))
                return Error.Validation("Relationship projection requires a local concept document.")
                    .ToFailureResult<KnowledgeImportEdge[]>();

            var root = Path.GetFullPath(bundlePath);
            var relativePath = document.Reference["concept:".Length..].Replace('/', Path.DirectorySeparatorChar) + ".md";
            var filePath = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!IsWithin(root, filePath))
                return Error.Validation("A concept reference is outside the configured knowledge bundle.")
                    .ToFailureResult<KnowledgeImportEdge[]>();

            var known = knownReferences
                .Append(document.Reference)
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(reference => reference, _ => document, StringComparer.Ordinal);
            var edges = new List<KnowledgeImportEdge>();
            var lines = document.Markdown.Split('\n');
            var parsed = Markdown.Parse(document.Markdown, Pipeline);
            foreach (var link in parsed.Descendants<LinkInline>())
            {
                var target = link.UrlSpan.Length > 0
                    ? document.Markdown.Substring(link.UrlSpan.Start, link.UrlSpan.Length) : link.Url ?? "";
                if (TryMakeEdge(root, filePath, document, lines[link.Line].Trim(), target,
                    link.Line + 1, known, "links_to", "MarkdownLink", out var edge, repositoryRoot))
                    edges.Add(edge);
            }
            var codeLines = parsed.Descendants<CodeBlock>()
                .SelectMany(block => Enumerable.Range(block.Line, document.Markdown[block.Span.Start..(block.Span.End + 1)].Count(c => c == '\n') + 1))
                .ToHashSet();
            for (var index = 0; index < lines.Length; index++)
            {
                if (codeLines.Contains(index))
                    continue;
                var source = FootnoteSource.Match(lines[index]);
                if (source.Success
                    && TryMakeEdge(root, filePath, document, lines[index].Trim(), source.Groups[1].Value,
                        index + 1, known, "derived_from", "Provenance", out var sourceEdge, repositoryRoot))
                    edges.Add(sourceEdge);
            }

            var yaml = new YamlStream();
            yaml.Load(new StringReader(document.RawFrontmatter));
            if (yaml.Documents.Count == 1 && yaml.Documents[0].RootNode is YamlMappingNode mapping)
            {
                var resources = new List<YamlScalarNode>();
                void AddResource(YamlMappingNode source)
                {
                    if (source.Children.TryGetValue(new YamlScalarNode("resource"), out var resource)
                        && resource is YamlScalarNode scalar)
                        resources.Add(scalar);
                }
                AddResource(mapping);
                if (mapping.Children.TryGetValue(new YamlScalarNode("sources"), out var sources)
                    && sources is YamlSequenceNode sequence)
                    foreach (var source in sequence.Children.OfType<YamlMappingNode>())
                        AddResource(source);
                foreach (var resource in resources)
                    if (TryMakeEdge(root, filePath, document, "Source resource declared in frontmatter.",
                        resource.Value ?? "", (int)resource.Start.Line + 1, known, "derived_from", "Provenance",
                        out var sourceEdge, repositoryRoot))
                        edges.Add(sourceEdge);
            }

            var parent = Path.GetDirectoryName(document.Reference["concept:".Length..])?.Replace('\\', '/');
            while (!string.IsNullOrEmpty(parent))
            {
                var parentReference = $"concept:{parent}/index";
                if (known.ContainsKey(parentReference))
                    edges.Add(new KnowledgeImportEdge(
                        document.Reference,
                        parentReference,
                        "contained_in",
                        "DirectoryContainment",
                        $"The document is stored under '{parent}'.",
                        null,
                        null,
                        parentReference,
                        true));
                parent = Path.GetDirectoryName(parent)?.Replace('\\', '/');
            }

            return edges.ToArray().ToResult();
        }
        catch (Exception exception) when (exception is ArgumentException or YamlException)
        {
            return Error.Validation("A relationship contains an unsafe path or invalid source declaration.")
                .ToFailureResult<KnowledgeImportEdge[]>();
        }
    }

    private static bool TryMakeEdge(
        string root,
        string filePath,
        KnowledgeImportDocument document,
        string context,
        string originalTarget,
        int line,
        IReadOnlyDictionary<string, KnowledgeImportDocument> known,
        string relation,
        string origin,
        out KnowledgeImportEdge edge,
        string? repositoryRoot = null)
    {
        edge = default!;
        if (string.IsNullOrWhiteSpace(originalTarget))
            return false;

        var anchorIndex = originalTarget.IndexOf('#');
        var anchor = anchorIndex >= 0 ? originalTarget[(anchorIndex + 1)..] : null;
        var targetWithoutAnchor = anchorIndex >= 0 ? originalTarget[..anchorIndex] : originalTarget;
        var target = targetWithoutAnchor.Length == 0
            ? document.Reference
            : ResolveTarget(root, filePath, targetWithoutAnchor, repositoryRoot);

        string toReference;
        var resolved = false;
        if (target.StartsWith("concept:", StringComparison.Ordinal))
        {
            toReference = target;
            resolved = known.ContainsKey(toReference);
        }
        else if (target.StartsWith("source:", StringComparison.Ordinal))
        {
            toReference = target;
            resolved = known.ContainsKey(toReference);
        }
        else if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            toReference = $"external:{uri}";
        }
        else
        {
            var normalized = target.Replace('\\', '/').TrimStart('/');
            if (normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                normalized = normalized[..^3];
            toReference = $"concept:{normalized}";
            resolved = known.ContainsKey(toReference);
        }

        edge = new KnowledgeImportEdge(
            document.Reference,
            toReference,
            relation,
            origin,
            context,
            line.ToString(System.Globalization.CultureInfo.InvariantCulture),
            anchor,
            originalTarget,
            resolved);
        return true;
    }

    private static string ResolveTarget(string root, string filePath, string target, string? repositoryRoot = null)
    {
        if (target.StartsWith("concept:", StringComparison.Ordinal))
        {
            if (!ValidSubmittedPath(target["concept:".Length..]))
                throw new ArgumentException("A concept target must use a safe relative reference.");
            return target;
        }
        if (target.StartsWith("source:", StringComparison.Ordinal))
        {
            if (!ValidSubmittedPath(target["source:".Length..]))
                throw new ArgumentException("A source target must use a safe relative reference.");
            return target;
        }
        if (target.Contains(':'))
        {
            if (target.Length > 1 && target[1] == ':' || !Uri.TryCreate(target, UriKind.Absolute, out var uri)
                || uri.IsFile)
                throw new ArgumentException("A local target cannot use an absolute file path.");
            return target;
        }
        var targetWithoutAnchor = target.Split('#', '?')[0];
        targetWithoutAnchor = Uri.UnescapeDataString(targetWithoutAnchor);
        if (targetWithoutAnchor.Contains('\\') || targetWithoutAnchor.StartsWith("//", StringComparison.Ordinal)
            || targetWithoutAnchor.Any(character => char.IsControl(character) || character is '%' or ':'))
            throw new ArgumentException("A local target contains unsafe path characters.");
        if (targetWithoutAnchor.Length == 0)
            return $"concept:{Path.GetRelativePath(root, filePath).Replace('\\', '/')[..^3]}";

        var repoRoot = repositoryRoot ?? Directory.GetParent(root)?.FullName ?? root;
        var resolvedPath = targetWithoutAnchor.StartsWith('/')
            ? Path.GetFullPath(Path.Combine(root, targetWithoutAnchor.TrimStart('/')))
            : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(filePath)!, targetWithoutAnchor));
        if (IsWithin(root, resolvedPath))
            return Path.GetRelativePath(root, resolvedPath).Replace('\\', '/');
        if (IsWithin(repoRoot, resolvedPath))
            return $"source:{Path.GetRelativePath(repoRoot, resolvedPath).Replace('\\', '/')}";
        throw new ArgumentException("A local target escapes the declared repository layout.");
    }

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static bool TryReadFrontmatter(string markdown, out string frontmatter)
    {
        frontmatter = string.Empty;
        var lines = markdown.Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd('\r') != "---")
            return true;
        for (var index = 1; index < lines.Length; index++)
        {
            if (lines[index].TrimEnd('\r') != "---")
                continue;
            frontmatter = string.Join('\n', lines[1..index]).TrimEnd('\r');
            return true;
        }
        return false;
    }

}
