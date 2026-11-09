using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record SetWorkItemDependenciesCommand(
    WorkItemId WorkItemId, WorkItemId[] Dependencies, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkItemId>;
