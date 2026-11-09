using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class ImportKnowledgeHandler(
    IKnowledgeBundleReader bundleReader,
    IKnowledgeCorpusStore corpusStore,
    IUnitOfWork unitOfWork,
    KnowledgeCorpusOptions options)
    : ICommandHandler<ImportKnowledgeCommand, KnowledgeImportResponse>
{
    public async Task<Result<KnowledgeImportResponse>> HandleAsync(
        ImportKnowledgeCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Context is null || command.Context.ActorId == Guid.Empty
            || command.Context.Now == default || command.Context.Now.Offset != TimeSpan.Zero)
            return Error.Validation("A knowledge import requires an actor and UTC timestamp.")
                .ToFailureResult<KnowledgeImportResponse>();

        var readResult = await bundleReader.ReadAsync(options.BundlePath, cancellationToken);
        if (!readResult.IsSuccessGetValue(out var batch))
            return readResult.Error.ToFailureResult<KnowledgeImportResponse>();

        return await unitOfWork.ExecuteAsync(
            ct => corpusStore.ImportAsync(
                batch,
                new KnowledgeMutationContext(command.Context.ActorId.ToString("D"), command.Context.Now),
                ct),
            cancellationToken);
    }
}
