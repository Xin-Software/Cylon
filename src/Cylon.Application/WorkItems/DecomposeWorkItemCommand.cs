using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record DecomposeWorkItemCommand(
    WorkItemId WorkItemId, WorkItemChildSpecification[] Children, MutationContext Context) : ICommand<WorkItemId[]>;
