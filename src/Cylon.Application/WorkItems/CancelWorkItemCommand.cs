using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record CancelWorkItemCommand(
    WorkItemId WorkItemId, string Reason, MutationContext Context) : ICommand<WorkItemId>;
