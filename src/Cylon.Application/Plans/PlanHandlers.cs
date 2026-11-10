using Cylon.Application;
using Cylon.Application.Contracts.Plans;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;
using Xin.Libs.Results;
using ContractPlanStatus = Cylon.Application.Contracts.Plans.PlanStatus;
using DomainPlanStatus = Cylon.Domain.Plans.PlanStatus;

namespace Cylon.Application.Plans;

public sealed class CreatePlanHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<CreatePlanCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(CreatePlanCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = PlanMutations.Create(command.Title, command.Body, command.Context.ToDomain()!);
        if (!result.IsSuccessGetValue(out var created))
            return Task.FromResult(result.Error.ToFailureResult<PlanIdResponse>());
        var (plan, events) = created;
        var added = plans.Add(plan);
        if (added.IsFailure)
            return Task.FromResult(added.Error.ToFailureResult<PlanIdResponse>());
        eventSink.AddRange(events);
        return Task.FromResult(new PlanIdResponse(plan.Id.Value).ToResult());
    }
}

public sealed class SetPlanTitleHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<SetPlanTitleCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(SetPlanTitleCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.SetTitle(command.ExpectedRevision, command.Title, command.Context.ToDomain()!)));
}

public sealed class SetPlanBodyHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<SetPlanBodyCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(SetPlanBodyCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.SetBody(command.ExpectedRevision, command.Body, command.Context.ToDomain()!)));
}

public sealed class AddPlanChecklistItemHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<AddPlanChecklistItemCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(AddPlanChecklistItemCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.AddChecklistItem(command.ExpectedRevision,
                new PlanChecklistItemId(command.ItemId), command.Text, command.Context.ToDomain()!)));
}

public sealed class EditPlanChecklistItemHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<EditPlanChecklistItemCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(EditPlanChecklistItemCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.EditChecklistItem(command.ExpectedRevision,
                new PlanChecklistItemId(command.ItemId), command.Text, command.Context.ToDomain()!)));
}

public sealed class RemovePlanChecklistItemHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<RemovePlanChecklistItemCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(RemovePlanChecklistItemCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.RemoveChecklistItem(command.ExpectedRevision,
                new PlanChecklistItemId(command.ItemId), command.Context.ToDomain()!)));
}

public sealed class ReorderPlanChecklistHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<ReorderPlanChecklistCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(ReorderPlanChecklistCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.ReorderChecklist(command.ExpectedRevision,
                command.ItemIds?.Select(static id => new PlanChecklistItemId(id))!,
                command.Context.ToDomain()!)));
}

public sealed class SetPlanChecklistItemCheckedHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<SetPlanChecklistItemCheckedCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(SetPlanChecklistItemCheckedCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.SetChecklistItemChecked(command.ExpectedRevision,
                new PlanChecklistItemId(command.ItemId), command.IsChecked, command.Context.ToDomain()!)));
}

public sealed class AgreePlanHandler(
    IStore<Plan, PlanId> plans,
    IStore<WorkActor, WorkActorId> actors,
    IEventSink eventSink)
    : ICommandHandler<AgreePlanCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(AgreePlanCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteWithActorAsync(command.PlanId, command.ExpectedVersion, command.Context.ActorId,
            plans, actors, eventSink, cancellationToken,
            (plan, actor) => plan.Agree(command.ExpectedRevision, actor, command.Context.ToDomain()!));
}

public sealed class WithdrawPlanAgreementHandler(
    IStore<Plan, PlanId> plans,
    IStore<WorkActor, WorkActorId> actors,
    IEventSink eventSink)
    : ICommandHandler<WithdrawPlanAgreementCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(WithdrawPlanAgreementCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteWithActorAsync(command.PlanId, command.ExpectedVersion, command.Context.ActorId,
            plans, actors, eventSink, cancellationToken,
            (plan, actor) => plan.WithdrawAgreement(command.ExpectedRevision, actor, command.Context.ToDomain()!));
}

public sealed class ClosePlanHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<ClosePlanCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(ClosePlanCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.Close(command.ExpectedRevision, command.Context.ToDomain()!)));
}

public sealed class AbandonPlanHandler(IStore<Plan, PlanId> plans, IEventSink eventSink)
    : ICommandHandler<AbandonPlanCommand, PlanIdResponse>
{
    public Task<Result<PlanIdResponse>> HandleAsync(AbandonPlanCommand command, CancellationToken cancellationToken = default) =>
        PlanMutationSupport.ExecuteAsync(command.PlanId, command.ExpectedVersion, plans, eventSink, cancellationToken,
            plan => Task.FromResult(plan.Abandon(command.ExpectedRevision, command.Context.ToDomain()!)));
}

public sealed class GetPlanHandler(IStore<Plan, PlanId> plans)
    : IQueryHandler<GetPlanQuery, PlanReadModel>
{
    public async Task<Result<PlanReadModel>> HandleAsync(GetPlanQuery query, CancellationToken cancellationToken = default)
    {
        var loaded = await plans.LoadAsync(new PlanId(query.PlanId), cancellationToken).ConfigureAwait(false);
        return loaded.IsSuccessGetValue(out var plan)
            ? plan.ToContract().ToResult()
            : loaded.Error.ToFailureResult<PlanReadModel>();
    }
}

public sealed class ListPlansHandler(IPlanReadStore planReadStore)
    : IQueryHandler<ListPlansQuery, PagedResponse<PlanReadModel>>
{
    private const int MaximumPageSize = 100;

    public async Task<Result<PagedResponse<PlanReadModel>>> HandleAsync(
        ListPlansQuery query, CancellationToken cancellationToken = default)
    {
        if (query.Page < 1)
            return Error.Validation("Page must be greater than zero.")
                .ToFailureResult<PagedResponse<PlanReadModel>>();
        if (query.PageSize is < 1 or > MaximumPageSize)
            return Error.Validation($"Page size must be between 1 and {MaximumPageSize}.")
                .ToFailureResult<PagedResponse<PlanReadModel>>();
        if (query.Status.HasValue && !Enum.IsDefined(query.Status.Value))
            return Error.Validation("Status is invalid.").ToFailureResult<PagedResponse<PlanReadModel>>();
        var offset = ((long)query.Page - 1) * query.PageSize;
        if (offset > int.MaxValue)
            return Error.Validation("The requested page offset is too large.")
                .ToFailureResult<PagedResponse<PlanReadModel>>();
        var result = await planReadStore.ReadPageAsync(
            (int)offset, query.PageSize, query.Status, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccessGetValue(out var page))
            return result.Error.ToFailureResult<PagedResponse<PlanReadModel>>();
        return new PagedResponse<PlanReadModel>
        {
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = page.TotalCount,
            TotalPages = (int)(((long)page.TotalCount + query.PageSize - 1) / query.PageSize),
            Items = page.Items
        }.ToResult();
    }
}

internal static class PlanMutationSupport
{
    public static async Task<Result<PlanIdResponse>> ExecuteAsync(
        Guid planId,
        int? expectedVersion,
        IStore<Plan, PlanId> plans,
        IEventSink eventSink,
        CancellationToken cancellationToken,
        Func<Plan, Task<Result<(Plan, Event[])>>> mutate)
    {
        var error = ValidateExpectedVersion(expectedVersion);
        if (error is not null)
            return error.ToFailureResult<PlanIdResponse>();
        var loaded = await plans.LoadAsync(new PlanId(planId), cancellationToken).ConfigureAwait(false);
        if (!loaded.IsSuccessGetValue(out var plan))
            return loaded.Error.ToFailureResult<PlanIdResponse>();
        error = ValidateExpectedVersion(expectedVersion, plan.Version);
        if (error is not null)
            return error.ToFailureResult<PlanIdResponse>();
        var result = await mutate(plan).ConfigureAwait(false);
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<PlanIdResponse>();
        var saved = await plans.SaveAsync(plan, cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<PlanIdResponse>();
        eventSink.AddRange(changed.Item2);
        return new PlanIdResponse(plan.Id.Value).ToResult();
    }

    public static async Task<Result<PlanIdResponse>> ExecuteWithActorAsync(
        Guid planId,
        int? expectedVersion,
        Guid actorId,
        IStore<Plan, PlanId> plans,
        IStore<WorkActor, WorkActorId> actors,
        IEventSink eventSink,
        CancellationToken cancellationToken,
        Func<Plan, WorkActor, Result<(Plan, Event[])>> mutate)
    {
        var error = ValidateExpectedVersion(expectedVersion);
        if (error is not null)
            return error.ToFailureResult<PlanIdResponse>();
        var loaded = await plans.LoadAsync(new PlanId(planId), cancellationToken).ConfigureAwait(false);
        if (!loaded.IsSuccessGetValue(out var plan))
            return loaded.Error.ToFailureResult<PlanIdResponse>();
        error = ValidateExpectedVersion(expectedVersion, plan.Version);
        if (error is not null)
            return error.ToFailureResult<PlanIdResponse>();
        var actorResult = await actors.LoadAsync(new WorkActorId(actorId), cancellationToken).ConfigureAwait(false);
        if (!actorResult.IsSuccessGetValue(out var actor))
        {
            if (actorResult.Error is NotFoundError)
                return new NotFoundError($"Configured plan actor '{actorId:D}'")
                    .ToFailureResult<PlanIdResponse>();
            return actorResult.Error.ToFailureResult<PlanIdResponse>();
        }
        if (actor.Kind != WorkActorKind.Human)
            return new ValidationError("The configured plan actor is not a Human.")
                .ToFailureResult<PlanIdResponse>();
        if (!actor.IsActive)
            return new ValidationError("The configured plan actor is inactive.")
                .ToFailureResult<PlanIdResponse>();

        var result = mutate(plan, actor);
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<PlanIdResponse>();
        var saved = await plans.SaveAsync(plan, cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<PlanIdResponse>();
        eventSink.AddRange(changed.Item2);
        return new PlanIdResponse(plan.Id.Value).ToResult();
    }

    private static Error? ValidateExpectedVersion(int? expectedVersion, int? currentVersion = null)
    {
        if (expectedVersion is null or <= 0)
            return Error.Validation("Expected plan version must be greater than zero.");
        if (currentVersion.HasValue && expectedVersion.Value != currentVersion.Value)
            return new ConcurrencyError(
                $"Expected plan version {expectedVersion.Value}, but current version is {currentVersion.Value}.");
        return null;
    }
}

public static class PlanContractMappings
{
    public static PlanReadModel ToContract(this Plan plan) =>
        new(plan.Id.Value, plan.Title, plan.Body,
            plan.Checklist.Select(item => new PlanChecklistItemReadModel(item.Id.Value, item.Text, item.IsChecked)).ToArray(),
            (ContractPlanStatus)plan.Status, plan.Version, plan.Revision, plan.AgreedRevision,
            plan.AgreedBy?.Value, plan.AgreedAt, plan.CreatedAt, plan.UpdatedAt,
            MapAgreementAttribution(plan));

    private static Cylon.Application.Contracts.CallerAttribution? MapAgreementAttribution(Plan plan) =>
        plan.AgreementAttribution is { } attribution
            ? ContractMappings.ToContract(attribution)
            : plan.AgreedRevision.HasValue
                ? ContractMappings.ToContract(Cylon.Domain.CallerAttribution.UnknownLegacy())
                : null;

    public static DomainPlanStatus ToDomain(this ContractPlanStatus status) => (DomainPlanStatus)status;
}
