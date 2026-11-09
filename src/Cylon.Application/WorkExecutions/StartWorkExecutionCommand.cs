using Cylon.Domain;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkExecutions;

public sealed record StartWorkExecutionCommand(
    WorkItemId WorkItemId, string? Provider, string? Model, MutationContext Context)
    : ICommand<WorkExecutionId>;
