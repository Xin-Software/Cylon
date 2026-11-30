using ContractActorKind = Cylon.Application.Contracts.WorkActors.WorkActorKind;
using ContractExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;
using ContractRecoveryDecision = Cylon.Application.Contracts.WorkReviews.WorkRecoveryDecision;
using ContractReviewCriterionInput = Cylon.Application.Contracts.WorkReviews.WorkReviewCriterionInput;
using ContractReviewVerdict = Cylon.Application.Contracts.WorkReviews.WorkReviewVerdict;
using ContractVerificationCriterion = Cylon.Application.Contracts.WorkItems.VerificationCriterion;
using ContractVerificationMethod = Cylon.Application.Contracts.WorkItems.VerificationMethod;
using ContractWorkItemChildSpecification = Cylon.Application.Contracts.WorkItems.WorkItemChildSpecification;
using ContractWorkItemDifficulty = Cylon.Application.Contracts.WorkItems.WorkItemDifficulty;
using ContractWorkItemKind = Cylon.Application.Contracts.WorkItems.WorkItemKind;
using ContractWorkItemStatus = Cylon.Application.Contracts.WorkItems.WorkItemStatus;
using DomainActorKind = Cylon.Domain.WorkActors.WorkActorKind;
using DomainAttributionKind = Cylon.Domain.AttributionKind;
using DomainAttributionSource = Cylon.Domain.AttributionSource;
using DomainCallerAttribution = Cylon.Domain.CallerAttribution;
using DomainExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainRecoveryDecision = Cylon.Domain.WorkReviews.WorkRecoveryDecision;
using DomainReviewCriterionInput = Cylon.Domain.WorkReviews.WorkReviewCriterionInput;
using DomainReviewVerdict = Cylon.Domain.WorkReviews.WorkReviewVerdict;
using DomainVerificationCriterion = Cylon.Domain.WorkItems.VerificationCriterion;
using DomainVerificationCriterionId = Cylon.Domain.WorkItems.VerificationCriterionId;
using DomainVerificationMethod = Cylon.Domain.WorkItems.VerificationMethod;
using DomainWorkItemChildSpecification = Cylon.Domain.WorkItems.WorkItemChildSpecification;
using DomainWorkItemDifficulty = Cylon.Domain.WorkItems.WorkItemDifficulty;
using DomainWorkItemId = Cylon.Domain.WorkItems.WorkItemId;
using DomainWorkItemKind = Cylon.Domain.WorkItems.WorkItemKind;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;
using Xin.Libs.Results;

namespace Cylon.Application;

public static class ContractMappings
{
    public static Cylon.Application.Contracts.WorkItems.WorkItemReadModel ToContract(this Cylon.Domain.WorkItems.WorkItem item) =>
        new(
            item.Id.Value,
            item.ParentId?.Value,
            item.Title,
            item.Description,
            item.Version,
            item.Status.ToContract(),
            item.Kind.ToContract(),
            item.Dependencies.Select(dependency => dependency.Value).ToArray(),
            item.VerificationCriteria.Select(criterion =>
                new Cylon.Application.Contracts.WorkItems.VerificationCriterionReadModel(
                    criterion.Id.Value,
                    criterion.Description,
                    criterion.VerificationMethod.ToContract(),
                    criterion.VerificationHint)).ToArray(),
            item.CreatedAt,
            item.UpdatedAt,
            item.CurrentExecutionId?.Value,
            item.AttemptCount,
            item.PlanId?.Value,
            item.Difficulty.ToContract());

    public static DomainWorkItemStatus ToDomain(this ContractWorkItemStatus value) => (DomainWorkItemStatus)value;

    public static ContractWorkItemStatus ToContract(this DomainWorkItemStatus value) => (ContractWorkItemStatus)value;

    public static DomainWorkItemKind ToDomain(this ContractWorkItemKind value) => (DomainWorkItemKind)value;

    public static ContractWorkItemKind ToContract(this DomainWorkItemKind value) => (ContractWorkItemKind)value;

    public static DomainWorkItemDifficulty ToDomain(this ContractWorkItemDifficulty value) =>
        (DomainWorkItemDifficulty)value;

    public static DomainWorkItemDifficulty? ToDomain(this ContractWorkItemDifficulty? value) =>
        (DomainWorkItemDifficulty?)value;

    public static ContractWorkItemDifficulty? ToContract(this DomainWorkItemDifficulty? value) =>
        (ContractWorkItemDifficulty?)value;

    public static DomainVerificationMethod ToDomain(this ContractVerificationMethod value) => (DomainVerificationMethod)value;

    public static ContractVerificationMethod ToContract(this DomainVerificationMethod value) => (ContractVerificationMethod)value;

    public static DomainActorKind ToDomain(this ContractActorKind value) => (DomainActorKind)value;

    public static ContractActorKind ToContract(this DomainActorKind value) => (ContractActorKind)value;

    public static DomainExecutionOutcome ToDomain(this ContractExecutionOutcome value) => (DomainExecutionOutcome)value;

    public static ContractExecutionOutcome ToContract(this DomainExecutionOutcome value) => (ContractExecutionOutcome)value;

    public static DomainReviewVerdict ToDomain(this ContractReviewVerdict value) => (DomainReviewVerdict)value;

    public static ContractReviewVerdict ToContract(this DomainReviewVerdict value) => (ContractReviewVerdict)value;

    public static DomainRecoveryDecision ToDomain(this ContractRecoveryDecision value) => (DomainRecoveryDecision)value;

    public static ContractRecoveryDecision ToContract(this DomainRecoveryDecision value) => (ContractRecoveryDecision)value;

    public static Result<DomainCallerAttribution> ToDomain(this Cylon.Application.Contracts.CallerAttribution? value)
    {
        if (value is null)
            return Error.Validation("Caller attribution is required.").ToFailureResult<DomainCallerAttribution>();

        var kind = (DomainAttributionKind)value.Kind;
        return value.Source switch
        {
            Cylon.Application.Contracts.AttributionSource.Caller =>
                DomainCallerAttribution.CreateCaller(kind, value.Label),
            Cylon.Application.Contracts.AttributionSource.Legacy =>
                DomainCallerAttribution.CreateLegacy(kind, value.Label),
            _ => Error.Validation("Attribution source must be Caller or Legacy.")
                .ToFailureResult<DomainCallerAttribution>()
        };
    }

    public static Cylon.Application.Contracts.CallerAttribution ToContract(this DomainCallerAttribution value) =>
        new(
            (Cylon.Application.Contracts.AttributionKind)value.Kind,
            value.Label,
            (Cylon.Application.Contracts.AttributionSource)value.Source);

    public static Cylon.Domain.MutationContext ToDomain(this Cylon.Application.Contracts.MutationContext? context)
    {
        if (context is null)
            return null!;

        if (context.LegacyActorId.HasValue && context.Attribution is not null)
            throw new ArgumentException(
                "A mutation context cannot contain caller attribution and a legacy actor ID.", nameof(context));

        if (context.LegacyActorId is Guid actorId)
            return new(new Cylon.Domain.WorkActors.WorkActorId(actorId), context.Now);

        var attributionResult = context.Attribution.ToDomain();
        if (attributionResult.IsFailure)
            throw new ArgumentException(attributionResult.Error!.Message, nameof(context));

        return Cylon.Domain.MutationContext.ForCaller(attributionResult.Value!, context.Now);
    }

    public static Result<DomainVerificationCriterion> ToDomain(this ContractVerificationCriterion? criterion) =>
        criterion is null
            ? Error.Validation("Verification criterion IDs must not be empty.").ToFailureResult<DomainVerificationCriterion>()
            : DomainVerificationCriterion.New(new DomainVerificationCriterionId(criterion.Id),
                criterion.Description, criterion.VerificationMethod.ToDomain(), criterion.VerificationHint);

    extension(ContractVerificationCriterion[]? criteria)
    {
        public Result<DomainVerificationCriterion[]> ToDomain() =>
            criteria is null
                ? Error.Validation("Verification criteria are required.").ToFailureResult<DomainVerificationCriterion[]>()
                : MapDomainArray(criteria, static criterion => criterion.ToDomain());
    }

    public static Result<DomainWorkItemChildSpecification> ToDomain(this ContractWorkItemChildSpecification specification)
    {
        var result = specification.VerificationCriteria.ToDomain();
        if (!result.IsSuccessGetValue(out var criteria))
            return result.Error.ToFailureResult<DomainWorkItemChildSpecification>();

        return new DomainWorkItemChildSpecification(
            new DomainWorkItemId(specification.Id),
            new DomainWorkItemId(specification.ParentId),
            specification.Title,
            specification.Description,
            specification.Kind.ToDomain(),
            specification.Dependencies is null
                ? null!
                : Array.ConvertAll(specification.Dependencies, static id => new DomainWorkItemId(id)),
            criteria,
            specification.Difficulty.ToDomain()).ToResult();
    }

    extension(ContractWorkItemChildSpecification[] specifications)
    {
        public Result<DomainWorkItemChildSpecification[]> ToDomain() =>
            MapDomainArray(specifications, static specification => specification.ToDomain());
    }

    private static Result<TDomain[]> MapDomainArray<TContract, TDomain>(
        TContract[] entries, Func<TContract, Result<TDomain>> map)
    {
        var mapped = new TDomain[entries.Length];
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = map(entries[index]);
            if (!entry.IsSuccessGetValue(out var value))
                return entry.Error.ToFailureResult<TDomain[]>();
            mapped[index] = value;
        }

        return mapped.ToResult();
    }

    public static DomainReviewCriterionInput? ToDomain(this ContractReviewCriterionInput? input) =>
        input is null
            ? null
            : new DomainReviewCriterionInput(
                new DomainVerificationCriterionId(input.CriterionId),
                input.Passed);
}
