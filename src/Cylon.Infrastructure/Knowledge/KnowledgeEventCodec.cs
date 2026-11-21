using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;
using Cylon.Application.Contracts.Knowledge;

namespace Cylon.Infrastructure.Knowledge;

public static class KnowledgeEventCodec
{
    // Version one uses definite-length tuples. Tags and sources keep their stored position.
    public static KnowledgeEventFile Encode(KnowledgeEvent item)
    {
        Validate(item);
        var w = new CborWriter(CborConformanceMode.Canonical);
        w.WriteStartArray(3);
        w.WriteInt32(1);
        WriteList(w, item.Parents.Order(StringComparer.Ordinal), w.WriteTextString);

        var d = item.Document;
        w.WriteStartArray(16);
        w.WriteTextString(d.Id.ToString("D"));
        w.WriteTextString(d.Reference);
        w.WriteTextString(d.Kind);
        w.WriteTextString(d.Markdown);
        w.WriteTextString(d.Title);
        w.WriteTextString(d.Description);
        w.WriteTextString(d.Lifecycle);
        w.WriteInt32(d.Revision);
        w.WriteTextString(d.CreatedAt);
        WriteOptional(w, d.UpdatedAt);
        w.WriteTextString(d.ContentHash);
        WriteOptional(w, d.Type);
        WriteList(w, d.Tags, w.WriteTextString);
        WriteList(w, d.Sources, source =>
        {
            w.WriteStartArray(3);
            w.WriteTextString(source.Resource);
            WriteOptional(w, source.CitationId);
            WriteOptional(w, source.Title);
            w.WriteEndArray();
        });
        WriteList(w, d.Aliases.OrderBy(a => a.Reference, StringComparer.Ordinal), alias =>
        {
            w.WriteStartArray(2);
            w.WriteTextString(alias.Reference);
            w.WriteTextString(alias.CreatedAt);
            w.WriteEndArray();
        });
        WriteList(w, d.Relationships.OrderBy(e => e.Edge.Id), edge => WriteRelationship(w, edge));
        w.WriteEndArray();
        w.WriteEndArray();
        var bytes = w.Encode();
        return new KnowledgeEventFile(Hash(bytes), bytes);
    }

    public static KnowledgeEvent Decode(KnowledgeEventFile file)
    {
        if (Hash(file.Bytes) != file.Id)
            throw new InvalidDataException("The knowledge event hash does not match its bytes.");

        try
        {
            var r = new CborReader(file.Bytes, CborConformanceMode.Canonical);
            Tuple(r, 3);
            if (r.ReadInt32() != 1)
                throw new InvalidDataException("Unsupported knowledge event version.");
            var parents = ReadList(r, r.ReadTextString);
            Tuple(r, 16);
            var document = new WorkspaceDocumentState(
                Guid.ParseExact(r.ReadTextString(), "D"), r.ReadTextString(), r.ReadTextString(),
                r.ReadTextString(), r.ReadTextString(), r.ReadTextString(), r.ReadTextString(),
                r.ReadInt32(), r.ReadTextString(), ReadOptional(r), r.ReadTextString(), ReadOptional(r),
                ReadList(r, r.ReadTextString), ReadList(r, () =>
                {
                    Tuple(r, 3);
                    var source = new KnowledgeSourceLink(r.ReadTextString(), ReadOptional(r), ReadOptional(r));
                    r.ReadEndArray();
                    return source;
                }), ReadList(r, () =>
                {
                    Tuple(r, 2);
                    var alias = new WorkspaceAliasState(r.ReadTextString(), r.ReadTextString());
                    r.ReadEndArray();
                    return alias;
                }), ReadList(r, () => ReadRelationship(r)));
            r.ReadEndArray();
            r.ReadEndArray();
            var item = new KnowledgeEvent(document, parents);
            if (r.BytesRemaining != 0 || Encode(item).Id != file.Id)
                throw new InvalidDataException("The knowledge event is not in canonical form.");
            return item;
        }
        catch (Exception ex) when (ex is CborContentException or FormatException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException("Invalid knowledge event encoding.", ex);
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Validate(KnowledgeEvent item)
    {
        var d = item.Document;
        ValidateDocument(d);
        if (item.Parents.Any(p => p.Length != 64 || !p.All(char.IsAsciiHexDigitLower)))
            throw new InvalidDataException("Invalid parent hash.");

        Unique(item.Parents);
        Unique(d.Aliases.Select(a => a.Reference));
        Unique(d.Sources.Select(s => s.Resource));
        Unique(d.Tags);
        Unique(d.Relationships.Select(e => e.Edge.Id));
        foreach (var alias in d.Aliases)
            Timestamp(alias.CreatedAt);
        foreach (var relationship in d.Relationships)
            Timestamp(relationship.CreatedAt);
        if (d.Relationships.Any(e => e.Edge.Id == Guid.Empty || e.Edge.EvidenceRevision <= 0
            || e.Edge.FromReference != d.Reference
            || (e.Edge.EvidenceReference == d.Reference && e.Edge.EvidenceRevision > d.Revision)))
            throw new InvalidDataException("Invalid outgoing relationship identity, source, or evidence revision.");
    }

    private static void ValidateDocument(WorkspaceDocumentState d)
    {
        if (!Enum.TryParse<KnowledgeDocumentKind>(d.Kind, true, out var kind)
            || !Enum.TryParse<KnowledgeDocumentLifecycle>(d.Lifecycle, true, out var lifecycle))
            throw new InvalidDataException("Invalid knowledge document kind or lifecycle.");
        string path = d.Reference[(d.Reference.IndexOf(':') + 1)..];
        var reference = kind switch
        {
            KnowledgeDocumentKind.Concept => KnowledgeReference.Concept(path),
            KnowledgeDocumentKind.Index => KnowledgeReference.Index(path),
            KnowledgeDocumentKind.Log => KnowledgeReference.Log(path),
            _ => throw new InvalidDataException("Events can contain only durable knowledge documents.")
        };
        if (!reference.IsSuccessGetValue(out var parsed) || parsed.ToString() != d.Reference
            || Hash(Encoding.UTF8.GetBytes(d.Markdown)) != d.ContentHash)
            throw new InvalidDataException("Invalid knowledge document reference or content hash.");
        var sources = d.Sources.Select(s => new KnowledgeDocumentSource(s.Resource, s.CitationId, s.Title)).ToArray();
        var result = KnowledgeDocument.New(new(d.Id), parsed, kind, d.Markdown, d.Title, d.Description,
            d.Tags, sources, d.Type, lifecycle, d.Revision, Timestamp(d.CreatedAt),
            d.UpdatedAt is null ? null : Timestamp(d.UpdatedAt));
        if (result.IsFailure) throw new InvalidDataException("Invalid knowledge document fields.");
    }

    private static DateTimeOffset Timestamp(string value)
    {
        if (!DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            || time.Offset != TimeSpan.Zero || time == default)
            throw new InvalidDataException("Invalid knowledge event timestamp.");
        return time;
    }

    private static void Unique<T>(IEnumerable<T> values)
    {
        var seen = new HashSet<T>();
        if (values.Any(value => !seen.Add(value)))
            throw new InvalidDataException("Duplicate knowledge event field.");
    }

    private static void WriteRelationship(CborWriter w, WorkspaceRelationshipState state)
    {
        var edge = state.Edge;
        w.WriteStartArray(13);
        w.WriteTextString(edge.Id.ToString("D"));
        w.WriteTextString(edge.FromReference);
        w.WriteTextString(edge.ToReference);
        w.WriteTextString(edge.Relation);
        w.WriteTextString(edge.Origin);
        w.WriteTextString(edge.EvidenceReference);
        w.WriteInt32(edge.EvidenceRevision);
        WriteOptional(w, edge.EvidenceLocation);
        w.WriteTextString(edge.Context);
        WriteOptional(w, edge.Anchor);
        WriteOptional(w, edge.OriginalTarget);
        w.WriteBoolean(edge.IsResolved);
        w.WriteTextString(state.CreatedAt);
        w.WriteEndArray();
    }

    private static WorkspaceRelationshipState ReadRelationship(CborReader r)
    {
        Tuple(r, 13);
        var edge = new KnowledgeRelationshipReadModel(Guid.ParseExact(r.ReadTextString(), "D"),
            r.ReadTextString(), r.ReadTextString(), r.ReadTextString(), r.ReadTextString(), r.ReadTextString(),
            r.ReadInt32(), ReadOptional(r), r.ReadTextString(), ReadOptional(r), ReadOptional(r), r.ReadBoolean());
        var result = new WorkspaceRelationshipState(edge, r.ReadTextString());
        r.ReadEndArray();
        return result;
    }

    private static void Tuple(CborReader r, int length)
    {
        if (r.ReadStartArray() != length)
            throw new InvalidDataException("Invalid knowledge event tuple length.");
    }

    private static void WriteOptional(CborWriter w, string? value)
    {
        if (value is null) w.WriteNull();
        else w.WriteTextString(value);
    }

    private static string? ReadOptional(CborReader r)
    {
        if (r.PeekState() != CborReaderState.Null) return r.ReadTextString();
        r.ReadNull();
        return null;
    }

    private static void WriteList<T>(CborWriter w, IEnumerable<T> values, Action<T> write)
    {
        var list = values.ToArray();
        w.WriteStartArray(list.Length);
        foreach (var value in list) write(value);
        w.WriteEndArray();
    }

    private static List<T> ReadList<T>(CborReader r, Func<T> read)
    {
        if (r.ReadStartArray() is null)
            throw new InvalidDataException("Indefinite-length knowledge event list.");
        var list = new List<T>();
        while (r.PeekState() != CborReaderState.EndArray) list.Add(read());
        r.ReadEndArray();
        return list;
    }
}
