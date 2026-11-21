namespace Cylon.Infrastructure.Knowledge;

public static class KnowledgeEventReplay
{
    public static KnowledgeReplayResult Replay(IEnumerable<KnowledgeEventFile> files) => Replay(files, out _);

    internal static KnowledgeReplayResult Replay(IEnumerable<KnowledgeEventFile> files,
        out IReadOnlyDictionary<string, KnowledgeEvent> verifiedEvents)
    {
        var events = new Dictionary<string, KnowledgeEvent>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!events.TryAdd(file.Id, KnowledgeEventCodec.Decode(file)))
                throw new InvalidDataException($"Duplicate event {file.Id}.");
        }

        var parents = new HashSet<string>(StringComparer.Ordinal);
        var roots = new HashSet<Guid>();
        var edgeOwners = new Dictionary<Guid, Guid>();
        foreach (var (id, item) in events)
        {
            ValidateParents(id, item, events);
            if (item.Parents.Count == 0 && !roots.Add(item.Document.Id))
                throw new InvalidDataException($"Document {item.Document.Id} has multiple roots.");
            parents.UnionWith(item.Parents);
            foreach (var edge in item.Document.Relationships)
            {
                if (!edgeOwners.TryAdd(edge.Edge.Id, item.Document.Id) && edgeOwners[edge.Edge.Id] != item.Document.Id)
                    throw new InvalidDataException($"Relationship {edge.Edge.Id} has multiple owners.");
            }
        }

        var leaves = events.Keys.Where(id => !parents.Contains(id))
            .GroupBy(id => events[id].Document.Id)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Order(StringComparer.Ordinal).ToArray());
        var documents = leaves.Where(entry => entry.Value.Count == 1)
            .ToDictionary(entry => entry.Key, entry => events[entry.Value[0]].Document);
        ResolveReferences(documents);
        verifiedEvents = events;
        return new KnowledgeReplayResult(documents, leaves);
    }

    private static void ValidateParents(string id, KnowledgeEvent item, Dictionary<string, KnowledgeEvent> events)
    {
        if (item.Parents.Count == 0) return;
        int maxRevision = 0;
        var aliases = item.Document.Aliases.Select(a => a.Reference).ToHashSet(StringComparer.Ordinal);
        foreach (string hash in item.Parents)
        {
            if (!events.TryGetValue(hash, out var parent) || parent.Document.Id != item.Document.Id)
                throw new InvalidDataException($"Event {id} has an absent parent or a parent from another document.");
            if (parent.Document.CreatedAt != item.Document.CreatedAt || parent.Document.Kind != item.Document.Kind)
                throw new InvalidDataException($"Event {id} changed immutable document fields.");
            if (parent.Document.Aliases.Any(a => !aliases.Contains(a.Reference))
                || (parent.Document.Reference != item.Document.Reference && !aliases.Contains(parent.Document.Reference)))
                throw new InvalidDataException($"Event {id} did not retain its moved reference.");
            maxRevision = Math.Max(maxRevision, parent.Document.Revision);
        }
        if ((long)maxRevision + 1 != item.Document.Revision)
            throw new InvalidDataException($"Event {id} does not advance its parent revision.");

        // A resolution joins independent branches. A parent and its ancestor cannot form a fork.
        if (item.Parents.Count < 2) return;
        var endpoints = item.Parents.ToHashSet(StringComparer.Ordinal);
        var pending = new Stack<string>(item.Parents.SelectMany(p => events[p].Parents));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var hash))
        {
            if (endpoints.Contains(hash))
                throw new InvalidDataException($"Resolution {id} names a redundant ancestor.");
            if (!visited.Add(hash)) continue;
            if (!events.TryGetValue(hash, out var ancestor))
                throw new InvalidDataException($"Missing ancestor {hash}.");
            foreach (var parent in ancestor.Parents) pending.Push(parent);
        }
    }

    // Walk every lineage together. A single remaining event belongs to every path.
    // Divergent revisions have no single state and cannot appear in revision-number queries.
    internal static IReadOnlyList<WorkspaceDocumentState> SharedHistory(
        IReadOnlyDictionary<string, KnowledgeEvent> events, IReadOnlyList<string> leaves)
    {
        var frontier = leaves.ToHashSet(StringComparer.Ordinal);
        var history = new List<WorkspaceDocumentState>();
        while (frontier.Count > 0)
        {
            if (frontier.Count == 1)
                history.Add(events[frontier.Single()].Document);
            var newest = frontier.Max(id => events[id].Document.Revision);
            foreach (var id in frontier.Where(id => events[id].Document.Revision == newest).ToArray())
            {
                frontier.Remove(id);
                frontier.UnionWith(events[id].Parents);
            }
        }
        history.Reverse();
        return history;
    }

    internal static void ResolveReferences(Dictionary<Guid, WorkspaceDocumentState> documents)
    {
        var names = new Dictionary<string, WorkspaceDocumentState>(StringComparer.Ordinal);
        foreach (var d in documents.Values)
        {
            foreach (var reference in d.Aliases.Select(a => a.Reference).Append(d.Reference))
            {
                if (!names.TryAdd(reference, d) && names[reference].Id != d.Id)
                    throw new InvalidDataException($"Multiple documents claim reference {reference}.");
            }
        }
        foreach (var d in documents.Values.ToArray())
        {
            var edges = d.Relationships.Select(state =>
            {
                var edge = state.Edge;
                if (names.TryGetValue(edge.ToReference, out var target))
                    edge = edge with { ToReference = target.Reference, IsResolved = true };
                return state with { Edge = edge };
            }).ToArray();
            documents[d.Id] = d with { Relationships = edges };
        }
    }
}
