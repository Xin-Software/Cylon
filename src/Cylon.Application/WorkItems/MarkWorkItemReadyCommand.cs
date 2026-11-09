using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record MarkWorkItemReadyCommand(
    WorkItemId WorkItemId, MutationContext Context, int? ExpectedVersion = null) : ICommand<WorkItemId>;
