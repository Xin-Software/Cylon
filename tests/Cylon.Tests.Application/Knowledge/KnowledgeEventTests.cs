using System.Security.Cryptography;
using System.Text;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Tests.Application.Knowledge;

public class KnowledgeEventTests
{
    private const string Time = "2026-11-21T01:00:00.0000000+00:00";

    [Fact]
    public void VersionOneSeedHasStableWireIdentity()
    {
        var d = Document("concept:subject") with { Id = Guid.Parse("d0826320-4bce-49b1-b5f7-f2a773ee1234") };
        Assert.Equal("1a0316ca496f490282bf5edc0d9a81d76da92a87076c4e193262abad08fcf89a", Encode(d).Id);
    }

    [Fact]
    public void CanonicalEncodingSortsUnorderedFieldsAndKeepsSourceOrder()
    {
        var left = new string('a', 64);
        var right = new string('b', 64);
        var document = Document("concept:subject") with
        {
            Aliases = [new("concept:old-z", Time), new("concept:old-a", Time)],
            Sources = [new("src/Z.cs", "z", "Z"), new("src/A.cs", null, null)],
            Tags = ["z", "a"]
        };
        var file = Encode(document, left, right);
        var reordered = Encode(document with { Aliases = document.Aliases.Reverse().ToArray() }, right, left);
        Assert.Equal(file.Id, reordered.Id);
        Assert.Equal(file.Bytes, reordered.Bytes);
        Assert.Equal(0x83, file.Bytes[0]);
        Assert.Equal(Hash(file.Bytes), file.Id);
        var decoded = KnowledgeEventCodec.Decode(file);
        Assert.Equal(document.Sources, decoded.Document.Sources);
        Assert.Equal(document.Tags, decoded.Document.Tags);
        Assert.Equal(file.Id, KnowledgeEventCodec.Encode(decoded).Id);
    }

    [Fact]
    public void VerifierRejectsChangedBytesWrongHashNoncanonicalAndDuplicateFiles()
    {
        var file = Encode(Document("concept:subject"));
        var modified = file.Bytes.ToArray();
        modified[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => KnowledgeEventCodec.Decode(file with { Bytes = modified }));
        Assert.Throws<InvalidDataException>(() => KnowledgeEventCodec.Decode(file with { Id = new string('0', 64) }));
        byte[] noncanonical = [file.Bytes[0], 0x18, 0x01, .. file.Bytes.Skip(2)];
        Assert.Throws<InvalidDataException>(() => KnowledgeEventCodec.Decode(new(Hash(noncanonical), noncanonical)));
        Assert.Throws<InvalidDataException>(() => KnowledgeEventReplay.Replay([file, file]));
    }

    [Fact]
    public void VerifierRejectsMissingCrossDocumentAndStaleParents()
    {
        var a = Document("concept:a");
        var b = Document("concept:b");
        var root = Encode(a);
        var foreign = Encode(b with { Revision = 2 }, root.Id);
        var stale = Encode(a, root.Id);
        Assert.Throws<InvalidDataException>(() => KnowledgeEventReplay.Replay([foreign]));
        Assert.Throws<InvalidDataException>(() => KnowledgeEventReplay.Replay([root, foreign]));
        Assert.Throws<InvalidDataException>(() => KnowledgeEventReplay.Replay([root, stale]));
        var successor = Encode(a with { Revision = 2 }, root.Id);
        var redundant = Encode(a with { Revision = 3 }, root.Id, successor.Id);
        Assert.Throws<InvalidDataException>(() => KnowledgeEventReplay.Replay([root, successor, redundant]));
    }

    [Fact]
    public void ForkStaysUnresolvedUntilBothLeavesAreJoined()
    {
        var d = Document("concept:subject") with { Revision = 17 };
        var root = Encode(d);
        var left = Encode(d with { Revision = 18, Title = "Left" }, root.Id);
        var right = Encode(d with { Revision = 18, Title = "Right" }, root.Id);
        var descendant = Encode(d with { Revision = 19, Title = "Later" }, right.Id);
        var other = Document("concept:other");
        var independent = Encode(other);
        var partial = KnowledgeEventReplay.Replay([descendant, root, independent, right, left]);
        Assert.False(partial.Documents.ContainsKey(d.Id));
        Assert.Equal(other.Id, partial.Documents[other.Id].Id);
        Assert.Equal(new[] { left.Id, descendant.Id }.Order(), partial.Leaves[d.Id]);
        var resolution = Encode(d with { Revision = 20, Title = "Both" }, left.Id, descendant.Id);
        var replay = KnowledgeEventReplay.Replay([right, resolution, left, descendant, root]);
        Assert.Equal([resolution.Id], replay.Leaves[d.Id]);
        Assert.Equal(20, replay.Documents[d.Id].Revision);
        Assert.Equal("Both", replay.Documents[d.Id].Title);
    }

    [Fact]
    public void ReplayPreservesStableEdgesEvidenceAliasesAndIncomingReferencesOnMove()
    {
        var source = Document("concept:source");
        var target = Document("concept:old");
        var edge = new KnowledgeRelationshipReadModel(Guid.NewGuid(), source.Reference, target.Reference,
            "supports", "explicit", source.Reference, 1, "line 1", "text", null, target.Reference, true);
        source = source with { Relationships = [new(edge, Time)] };
        var sourceRoot = Encode(source);
        var targetRoot = Encode(target);
        var moved = target with { Reference = "concept:new", Revision = 2, Aliases = [new(target.Reference, Time)] };
        var move = Encode(moved, targetRoot.Id);
        var replay = KnowledgeEventReplay.Replay([move, sourceRoot, targetRoot]);
        Assert.Equal(target.Id, replay.Documents[target.Id].Id);
        Assert.Equal(moved.Aliases, replay.Documents[target.Id].Aliases);
        var currentEdge = Assert.Single(replay.Documents[source.Id].Relationships);
        Assert.Equal(new WorkspaceRelationshipState(edge with { ToReference = moved.Reference }, Time), currentEdge);
        var removed = Encode(source with { Revision = 2, Relationships = [] }, sourceRoot.Id);
        Assert.Empty(KnowledgeEventReplay.Replay([sourceRoot, removed]).Documents[source.Id].Relationships);
    }

    [Fact]
    public void ReplayResolvesIncomingEdgesThatAlreadyNameTheMoveDestination()
    {
        var source = Document("concept:source");
        var target = Document("concept:old");
        var moved = target with { Reference = "concept:new", Revision = 2, Aliases = [new(target.Reference, Time)] };
        var edge = new KnowledgeRelationshipReadModel(Guid.NewGuid(), source.Reference, moved.Reference,
            "supports", "explicit", source.Reference, 1, null, "text", null, null, false);
        var root = Encode(target);
        var incoming = Encode(source with { Relationships = [new(edge, Time)] });
        Assert.False(KnowledgeEventReplay.Replay([root, incoming]).Documents[source.Id].Relationships.Single().Edge.IsResolved);
        var replay = KnowledgeEventReplay.Replay([incoming, Encode(moved, root.Id), root]);
        Assert.Equal(edge with { IsResolved = true }, Assert.Single(replay.Documents[source.Id].Relationships).Edge);
    }

    [Fact]
    public void VerifierRejectsFutureSourceEvidenceRevisions()
    {
        var d = Document("concept:source");
        var edge = new KnowledgeRelationshipReadModel(Guid.NewGuid(), d.Reference, "concept:target",
            "supports", "explicit", d.Reference, d.Revision + 1, null, "text", null, null, false);
        Assert.Throws<InvalidDataException>(() => Encode(d with { Relationships = [new(edge, Time)] }));
    }

    [Theory]
    [InlineData("yesterday")]
    [InlineData("2026-11-21T01:00:00.0000000+01:00")]
    public void VerifierRejectsInvalidAliasTimestamps(string time)
    {
        var d = Document("concept:subject") with { Aliases = [new("concept:old", time)] };
        Assert.Throws<InvalidDataException>(() => Encode(d));
    }

    private static WorkspaceDocumentState Document(string reference) =>
        new(Guid.NewGuid(), reference, "Concept", "Body", "Title", "Description", "Stable",
            1, Time, null, Hash(Encoding.UTF8.GetBytes("Body")), "Architecture", [], [], [], []);

    private static KnowledgeEventFile Encode(WorkspaceDocumentState document, params string[] parents) =>
        KnowledgeEventCodec.Encode(new(document, parents));

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
