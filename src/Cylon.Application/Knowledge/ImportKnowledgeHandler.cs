using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class ImportKnowledgeHandler(
    IKnowledgeBundleReader bundleReader,
    IKnowledgeCorpusStore corpusStore,
    IEventSink eventSink,
    KnowledgeCorpusOptions options)
    : ICommandHandler<ImportKnowledgeCommand, KnowledgeImportResponse>
{
    public async Task<Result<KnowledgeImportResponse>> HandleAsync(
        ImportKnowledgeCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!KnowledgeCommandContext.TryCreate(command.Context, out var context))
            return Error.Validation("A knowledge import requires valid caller attribution or a legacy actor and UTC time.")
                .ToFailureResult<KnowledgeImportResponse>();

        var readResult = await bundleReader.ReadAsync(options.BundlePath, cancellationToken);
        if (!readResult.IsSuccessGetValue(out var batch))
            return readResult.Error.ToFailureResult<KnowledgeImportResponse>();

        var result = await corpusStore.ImportAsync(batch, context, cancellationToken);
        if (!result.IsSuccessGetValue(out var imported))
            return result.Error.ToFailureResult<KnowledgeImportResponse>();

        eventSink.AddRange(imported.Events);
        return imported.Response.ToResult();
    }
}
