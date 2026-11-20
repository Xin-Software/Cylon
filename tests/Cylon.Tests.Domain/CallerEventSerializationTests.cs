using System.Text.Json;
using System.Text.Json.Nodes;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Tests.Domain;

public sealed class CallerEventSerializationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly CallerAttribution Attribution =
        CallerAttribution.CreateCaller(AttributionKind.Agent, "  copilot  ").Value!;
    private static readonly MutationContext Caller = MutationContext.ForCaller(Attribution, Now);
    private static readonly WorkActorId ActorId = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));

    [Fact]
    public void WorkEvents_WithCallerContext_SerializeClaimsAndPreserveBusinessSnapshots()
    {
        var item = WorkItem.New(new WorkItemId(Guid.NewGuid()), null, "Title", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [], [], Now, null, null, 0).Value!;
        var legacy = new MutationContext(ActorId, Now);
        AssertOnlyAttributionChanges(
            new WorkItemCreated(item, legacy), new WorkItemCreated(item, Caller), "ActorId");
        AssertOnlyAttributionChanges(
            new WorkItemTitleChanged(item, legacy, "Before", "After"),
            new WorkItemTitleChanged(item, Caller, "Before", "After"), "ActorId");
    }

    [Fact]
    public void KnowledgeEvents_WithCallerContext_SerializeClaimsAndPreserveBusinessSnapshots()
    {
        var reference = KnowledgeReference.Concept("audit-test").Value!;
        var document = KnowledgeDocument.New(new KnowledgeDocumentId(Guid.NewGuid()), reference,
            KnowledgeDocumentKind.Concept, "# Current", "Current", "", [], [], "note",
            KnowledgeDocumentLifecycle.Stable, 2, Now, null).Value!;
        var legacy = new KnowledgeMutationContext(ActorId.Value.ToString(), Now);
        var previousReference = KnowledgeReference.Concept("previous").Value!;
        AssertOnlyAttributionChanges(
            new KnowledgeDocumentCreated(document, legacy),
            new KnowledgeDocumentCreated(document, Caller), "Actor");
        AssertOnlyAttributionChanges(
            new KnowledgeDocumentUpdated(document, "# Before", "Before", "", [], [], "old-note",
                KnowledgeDocumentLifecycle.Draft, legacy),
            new KnowledgeDocumentUpdated(document, "# Before", "Before", "", [], [], "old-note",
                KnowledgeDocumentLifecycle.Draft, Caller), "Actor");
        AssertOnlyAttributionChanges(
            new KnowledgeDocumentMoved(document, previousReference, legacy),
            new KnowledgeDocumentMoved(document, previousReference, Caller), "Actor");
    }

    private static void AssertOnlyAttributionChanges(Event legacy, Event caller, string legacyField)
    {
        var historicalPayload = JsonSerializer.SerializeToNode(legacy, legacy.GetType())!.AsObject();
        var callerPayload = JsonSerializer.SerializeToNode(caller, caller.GetType())!.AsObject();
        Assert.True(historicalPayload.Remove(legacyField));
        Assert.False(historicalPayload.ContainsKey("Attribution"));
        historicalPayload.Add("Attribution", JsonSerializer.SerializeToNode(Attribution));
        Assert.False(callerPayload.ContainsKey(legacyField));
        Assert.True(JsonNode.DeepEquals(historicalPayload, callerPayload));
    }
}
