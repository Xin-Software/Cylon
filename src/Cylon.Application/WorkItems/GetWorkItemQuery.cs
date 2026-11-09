using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record GetWorkItemQuery(WorkItemId WorkItemId) : IQuery<WorkItemReadModel>;
