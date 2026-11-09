using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cylon.Application.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Knowledge;

internal sealed class KnowledgeBundleReader : IKnowledgeBundleReader
{
    private static readonly Regex MarkdownLink = new(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.Compiled);
    private static readonly Regex FootnoteSource = new(@"^\[\^[^\]]+\]:\s*(\S+)", RegexOptions.Compiled);
    private static readonly Regex ResourceSource = new(@"^\s*resource:\s*(\S+)", RegexOptions.Compiled);

    public Task<Result<KnowledgeImportBatch>> ReadAsync(
        string bundlePath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(bundlePath);
            var root = Path.GetFullPath(bundlePath);
            if (!Directory.Exists(root))
                return Task.FromResult(Error.Validation("The configured knowledge bundle directory does not exist.")
                    .ToFailureResult<KnowledgeImportBatch>());

            var paths = Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            var documents = new List<(KnowledgeImportDocument Document, string FilePath)>(paths.Length);
            foreach (var filePath in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                    return Task.FromResult(Error.Validation("Knowledge bundle files cannot be symbolic links.")
                        .ToFailureResult<KnowledgeImportBatch>());

                var bytes = File.ReadAllBytes(filePath);
                var markdown = new UTF8Encoding(false, true).GetString(bytes);
                var relativePath = Path.GetRelativePath(root, filePath).Replace('\\', '/');
                var pathWithoutExtension = relativePath[..^Path.GetExtension(relativePath).Length];
                var kind = Path.GetFileNameWithoutExtension(relativePath).ToLowerInvariant() switch
                {
                    "index" => KnowledgeDocumentKind.Index,
                    "log" => KnowledgeDocumentKind.Log,
                    _ => KnowledgeDocumentKind.Concept
                };
                var referenceResult = kind switch
                {
                    KnowledgeDocumentKind.Index => KnowledgeReference.Index(pathWithoutExtension),
                    KnowledgeDocumentKind.Log => KnowledgeReference.Log(pathWithoutExtension),
                    _ => KnowledgeReference.Concept(pathWithoutExtension)
                };
                if (!referenceResult.IsSuccessGetValue(out var reference))
                    return Task.FromResult(referenceResult.Error.ToFailureResult<KnowledgeImportBatch>());

                if (!TryReadFrontmatter(markdown, out var rawFrontmatter))
                    return Task.FromResult(Error.Validation($"Knowledge document '{relativePath}' has malformed frontmatter.")
                        .ToFailureResult<KnowledgeImportBatch>());
                if (!IsValidFrontmatter(rawFrontmatter))
                    return Task.FromResult(Error.Validation($"Knowledge document '{relativePath}' has malformed frontmatter.")
                        .ToFailureResult<KnowledgeImportBatch>());

                var conceptType = ReadScalar(rawFrontmatter, "type");
                if (kind == KnowledgeDocumentKind.Concept && string.IsNullOrWhiteSpace(conceptType))
                    conceptType = "Concept";
                var lifecycle = ReadScalar(rawFrontmatter, "lifecycle") ?? "Stable";
                var metadata = JsonSerializer.Serialize(new { rawFrontmatter });
                var document = new KnowledgeImportDocument(
                    reference.ToString(),
                    kind.ToString(),
                    markdown,
                    metadata,
                    rawFrontmatter,
                    conceptType,
                    lifecycle,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    ReadScalar(rawFrontmatter, "title") ?? Path.GetFileNameWithoutExtension(relativePath),
                    ReadScalar(rawFrontmatter, "description") ?? string.Empty,
                    ReadScalar(rawFrontmatter, "tags") ?? string.Empty,
                    SourcePath: null);
                documents.Add((document, filePath));
            }

            var repositoryRoot = Directory.GetParent(root)?.FullName ?? root;
            foreach (var directory in new[] { "docs", "tasks" })
            {
                var sourceDirectory = Path.Combine(repositoryRoot, directory);
                if (!Directory.Exists(sourceDirectory))
                    continue;
                foreach (var filePath in Directory.EnumerateFiles(sourceDirectory, "*.md", SearchOption.AllDirectories)
                             .OrderBy(path => path, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                        return Task.FromResult(Error.Validation("Approved source documents cannot be symbolic links.")
                            .ToFailureResult<KnowledgeImportBatch>());
                    var bytes = File.ReadAllBytes(filePath);
                    var markdown = new UTF8Encoding(false, true).GetString(bytes);
                    var sourcePath = Path.GetRelativePath(repositoryRoot, filePath).Replace('\\', '/');
                    var sourceReference = KnowledgeReference.RepositorySource(sourcePath);
                    if (!sourceReference.IsSuccessGetValue(out var reference))
                        return Task.FromResult(sourceReference.Error.ToFailureResult<KnowledgeImportBatch>());
                    if (!TryReadFrontmatter(markdown, out var rawFrontmatter) || !IsValidFrontmatter(rawFrontmatter))
                        return Task.FromResult(Error.Validation($"Approved source document '{sourcePath}' has malformed frontmatter.")
                            .ToFailureResult<KnowledgeImportBatch>());
                    var metadata = JsonSerializer.Serialize(new { rawFrontmatter, owner = "source", sourcePath });
                    var document = new KnowledgeImportDocument(
                        reference.ToString(),
                        KnowledgeDocumentKind.Source.ToString(),
                        markdown,
                        metadata,
                        rawFrontmatter,
                        null,
                        "Stable",
                        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                        ReadScalar(rawFrontmatter, "title") ?? Path.GetFileNameWithoutExtension(sourcePath),
                        ReadScalar(rawFrontmatter, "description") ?? string.Empty,
                        ReadScalar(rawFrontmatter, "tags") ?? string.Empty,
                        "source",
                        sourcePath);
                    documents.Add((document, filePath));
                }
            }

            var known = documents.ToDictionary(item => item.Document.Reference, item => item.Document, StringComparer.Ordinal);
            var edges = new List<KnowledgeImportEdge>();
            foreach (var (document, filePath) in documents)
            {
                var lines = document.Markdown.Split('\n');
                for (var index = 0; index < lines.Length; index++)
                {
                    foreach (Match match in MarkdownLink.Matches(lines[index]))
                    {
                        var target = match.Groups[2].Value.Split(' ', 2)[0];
                        if (TryMakeEdge(root, filePath, document, lines[index].Trim(), target,
                                index + 1, known, "links_to", "MarkdownLink", out var edge))
                            edges.Add(edge);
                    }

                    var source = FootnoteSource.Match(lines[index]);
                    if (source.Success
                        && TryMakeEdge(root, filePath, document, lines[index].Trim(), source.Groups[1].Value,
                            index + 1, known, "derived_from", "Provenance", out var sourceEdge))
                        edges.Add(sourceEdge);
                }

                var frontmatterLines = document.RawFrontmatter.Split('\n');
                for (var index = 0; index < frontmatterLines.Length; index++)
                {
                    var source = ResourceSource.Match(frontmatterLines[index]);
                    if (source.Success
                        && TryMakeEdge(root, filePath, document, "Source resource declared in frontmatter.",
                            source.Groups[1].Value, index + 1, known, "derived_from", "Provenance",
                            out var sourceEdge))
                        edges.Add(sourceEdge);
                }

                if (document.Owner == "source")
                    continue;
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
            }

            return Task.FromResult(new KnowledgeImportBatch(
                documents.Select(item => item.Document).ToArray(),
                edges.ToArray()).ToResult());
        }
        catch (DecoderFallbackException)
        {
            return Task.FromResult(Error.Validation("Knowledge bundle files must use valid UTF-8.")
                .ToFailureResult<KnowledgeImportBatch>());
        }
        catch (IOException)
        {
            return Task.FromResult(Error.System("The knowledge bundle could not be read.")
                .ToFailureResult<KnowledgeImportBatch>());
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult(Error.System("The knowledge bundle could not be read.")
                .ToFailureResult<KnowledgeImportBatch>());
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
        out KnowledgeImportEdge edge)
    {
        edge = default!;
        if (string.IsNullOrWhiteSpace(originalTarget))
            return false;

        var anchorIndex = originalTarget.IndexOf('#');
        var anchor = anchorIndex >= 0 ? originalTarget[(anchorIndex + 1)..] : null;
        var targetWithoutAnchor = anchorIndex >= 0 ? originalTarget[..anchorIndex] : originalTarget;
        var queryIndex = targetWithoutAnchor.IndexOf('?');
        if (queryIndex >= 0)
            targetWithoutAnchor = targetWithoutAnchor[..queryIndex];
        var target = Uri.TryCreate(targetWithoutAnchor, UriKind.Absolute, out var uri)
            ? uri.ToString()
            : ResolveTarget(root, filePath, targetWithoutAnchor);

        string toReference;
        var resolved = false;
        if (target.StartsWith("source:", StringComparison.Ordinal))
        {
            toReference = target;
            resolved = known.ContainsKey(toReference);
        }
        else if (Uri.TryCreate(target, UriKind.Absolute, out uri))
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

    private static string ResolveTarget(string root, string filePath, string target)
    {
        var targetWithoutAnchor = target.Split('#', '?')[0];
        if (targetWithoutAnchor.Length == 0)
            return $"concept:{Path.GetRelativePath(root, filePath).Replace('\\', '/')[..^3]}";

        var repoRoot = Directory.GetParent(root)?.FullName ?? root;
        var resolvedPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(filePath)!, targetWithoutAnchor));
        if (IsWithin(root, resolvedPath))
            return Path.GetRelativePath(root, resolvedPath).Replace('\\', '/');
        if (IsWithin(repoRoot, resolvedPath))
            return $"source:{Path.GetRelativePath(repoRoot, resolvedPath).Replace('\\', '/')}";
        return target;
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

    private static bool IsValidFrontmatter(string frontmatter)
    {
        var flowDelimiters = new Stack<char>();
        var quote = '\0';
        var escaped = false;
        foreach (var line in frontmatter.Split('\n'))
        {
            var value = line.Trim();
            if (value.Length == 0 || value.StartsWith('#') || value.StartsWith('-'))
                continue;
            var separator = line.IndexOf(':');
            if (separator <= 0 || string.IsNullOrWhiteSpace(line[..separator]))
                return false;

            for (var index = 0; index < line.Length; index++)
            {
                var character = line[index];
                if (quote == '"')
                {
                    if (escaped)
                    {
                        escaped = false;
                        continue;
                    }
                    if (character == '\\')
                    {
                        escaped = true;
                        continue;
                    }
                    if (character == '"')
                        quote = '\0';
                    continue;
                }
                if (quote == '\'')
                {
                    if (character == '\'' && index + 1 < line.Length && line[index + 1] == '\'')
                    {
                        index++;
                        continue;
                    }
                    if (character == '\'')
                        quote = '\0';
                    continue;
                }

                if (character == '#' && (index == 0 || char.IsWhiteSpace(line[index - 1])))
                    break;
                if (character is '"' or '\'')
                {
                    quote = character;
                    continue;
                }
                if (character is '[' or '{')
                    flowDelimiters.Push(character);
                else if (character is ']' or '}')
                {
                    var expected = character == ']' ? '[' : '{';
                    if (!flowDelimiters.TryPop(out var open) || open != expected)
                        return false;
                }
            }
        }
        return quote == '\0' && flowDelimiters.Count == 0 && !escaped;
    }

    private static string? ReadScalar(string frontmatter, string name)
    {
        var match = Regex.Match(frontmatter, $@"(?m)^{Regex.Escape(name)}:\s*(.*?)\s*$");
        if (!match.Success)
            return null;
        var value = match.Groups[1].Value;
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            value = value[1..^1];
        return value;
    }
}
