using Xin.Libs.Results;

namespace Cylon.Application.Auditing;

public interface IAuditLog
{
    Task<Result<Unit>> AppendAsync(
        AuditEntry entry,
        CancellationToken cancellationToken = default
    );

    Task<IReadOnlyList<AuditEntry>> ReadAsync(
        Guid aggregateId,
        CancellationToken cancellationToken = default
    );

    Task<IReadOnlyList<AuditEntry>> ReadAllAsync(
        CancellationToken cancellationToken = default
    );
}
