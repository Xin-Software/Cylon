using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record CreateWorkItemCommand(
    string Title,
    string Description,
    WorkItemKind Kind,
    MutationContext Context
) : ICommand<WorkItemId>;
