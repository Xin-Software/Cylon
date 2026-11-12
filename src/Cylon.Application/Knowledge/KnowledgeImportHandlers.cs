using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class PreviewKnowledgeImportHandler(
    IKnowledgeBundleReader reader, IKnowledgeImportStore store, IUnitOfWork unitOfWork,
    KnowledgeImportOptions options, TimeProvider clock)
    : ICommandHandler<PreviewKnowledgeImportCommand, KnowledgeImportPreview>
{
    public Task<Result<KnowledgeImportPreview>> HandleAsync(
        PreviewKnowledgeImportCommand command, CancellationToken cancellationToken = default)
    {
        if (!KnowledgeCommandContext.TryCreate(command.Context, out var context))
            return Task.FromResult(Error.Validation("A knowledge import requires valid caller attribution or a legacy actor and UTC time.")
                .ToFailureResult<KnowledgeImportPreview>());
        var parsed = reader.Parse(command.Submission, options);
        if (!parsed.IsSuccessGetValue(out var bundle))
            return Task.FromResult(parsed.Error.ToFailureResult<KnowledgeImportPreview>());
        var submittedBy = context.Attribution is { } attribution
            ? JsonSerializer.Serialize(new
            {
                kind = attribution.Kind == Cylon.Domain.AttributionKind.Human ? "human" : "agent",
                label = attribution.Label
            })
            : context.Actor;
        return unitOfWork.ExecuteAsync(ct => store.PreviewAsync(
            command.Submission.SubmissionId, bundle, clock.GetUtcNow(),
            submittedBy, options, ct), cancellationToken);
    }

}

public sealed class KnowledgeImportCleanupProcessor(
    IKnowledgeImportStore store, IUnitOfWork unitOfWork, TimeProvider clock)
{
    public Task<Result<Unit>> ProcessAsync(CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(ct => store.CleanupPreviewsAsync(clock.GetUtcNow(), ct), cancellationToken);
}

public sealed class GetKnowledgeImportHandler(
    IKnowledgeImportStore store, IUnitOfWork unitOfWork, TimeProvider clock)
    : ICommandHandler<GetKnowledgeImportCommand, KnowledgeImportPreview>
{
    public Task<Result<KnowledgeImportPreview>> HandleAsync(
        GetKnowledgeImportCommand command, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(ct => store.ReadPreviewAsync(
            command.SubmissionId, clock.GetUtcNow(), ct), cancellationToken);
}

public sealed class ApplyKnowledgeImportHandler(
    IKnowledgeImportStore store, IUnitOfWork unitOfWork, TimeProvider clock)
    : ICommandHandler<ApplyKnowledgeImportCommand, KnowledgeImportPreview>
{
    public Task<Result<KnowledgeImportPreview>> HandleAsync(
        ApplyKnowledgeImportCommand command, CancellationToken cancellationToken = default)
    {
        if (!KnowledgeCommandContext.TryCreate(command.Context, out var context))
            return Task.FromResult(Error.Validation("A knowledge import requires an actor and UTC timestamp.")
                .ToFailureResult<KnowledgeImportPreview>());
        return unitOfWork.ExecuteAsync(ct => store.ApplyPreviewAsync(command.SubmissionId,
            context.WithNow(clock.GetUtcNow()), ct), cancellationToken);
    }
}
