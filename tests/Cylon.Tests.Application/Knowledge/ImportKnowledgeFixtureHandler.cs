using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Knowledge;

public sealed record ImportKnowledgeFixtureCommand(MutationContext Context)
    : ICommand<KnowledgeImportResponse>, IOutsideUnitOfWorkCommand;

public sealed class ImportKnowledgeFixtureHandler(ICommandBus bus, KnowledgeCorpusOptions options)
    : ICommandHandler<ImportKnowledgeFixtureCommand, KnowledgeImportResponse>
{
    public async Task<Result<KnowledgeImportResponse>> HandleAsync(
        ImportKnowledgeFixtureCommand command, CancellationToken cancellationToken = default)
    {
        var documents = Directory.EnumerateFiles(options.BundlePath, "*.md", SearchOption.AllDirectories)
            .Select(path => new KnowledgeBundleDocument(
                Path.GetRelativePath(options.BundlePath, path).Replace('\\', '/'), File.ReadAllText(path)))
            .ToArray();
        var id = Guid.NewGuid();
        var preview = await bus.SendAsync<PreviewKnowledgeImportCommand, KnowledgeImportPreview>(
            new(new(id, "knowledge", documents), command.Context), cancellationToken);
        if (!preview.IsSuccess)
            return preview.Error.ToFailureResult<KnowledgeImportResponse>();
        var applied = await bus.SendAsync<ApplyKnowledgeImportCommand, KnowledgeImportPreview>(
            new(id, command.Context), cancellationToken);
        return applied.IsSuccess ? applied.Value!.Outcome!.ToResult()
            : applied.Error.ToFailureResult<KnowledgeImportResponse>();
    }
}
