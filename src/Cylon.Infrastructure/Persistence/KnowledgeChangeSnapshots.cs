using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal static class KnowledgeChangeSnapshots
{
    public static long ReadBrowse(SqlitePersistenceContext context) =>
        context.KnowledgeChanges.AsNoTracking()
            .Select(change => (long?)change.Sequence)
            .Max() ?? 0;

    public static long ReadContent(SqlitePersistenceContext context) =>
        context.KnowledgeChanges.AsNoTracking()
            .Where(change => change.ChangeKind != "indexing")
            .Select(change => (long?)change.Sequence)
            .Max() ?? 0;
}
