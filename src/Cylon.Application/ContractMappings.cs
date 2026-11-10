using ContractActorKind = Cylon.Application.Contracts.WorkActors.WorkActorKind;
using ContractExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;
using ContractRecoveryDecision = Cylon.Application.Contracts.WorkReviews.WorkRecoveryDecision;
using ContractReviewCriterionInput = Cylon.Application.Contracts.WorkReviews.WorkReviewCriterionInput;
using ContractReviewVerdict = Cylon.Application.Contracts.WorkReviews.WorkReviewVerdict;
using ContractVerificationCriterion = Cylon.Application.Contracts.WorkItems.VerificationCriterion;
using ContractVerificationMethod = Cylon.Application.Contracts.WorkItems.VerificationMethod;
using ContractWorkItemChildSpecification = Cylon.Application.Contracts.WorkItems.WorkItemChildSpecification;
using ContractWorkItemKind = Cylon.Application.Contracts.WorkItems.WorkItemKind;
using ContractWorkItemStatus = Cylon.Application.Contracts.WorkItems.WorkItemStatus;
using DomainActorKind = Cylon.Domain.WorkActors.WorkActorKind;
using DomainExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainRecoveryDecision = Cylon.Domain.WorkReviews.WorkRecoveryDecision;
using DomainReviewCriterionInput = Cylon.Domain.WorkReviews.WorkReviewCriterionInput;
using DomainReviewVerdict = Cylon.Domain.WorkReviews.WorkReviewVerdict;
using DomainVerificationCriterion = Cylon.Domain.WorkItems.VerificationCriterion;
using DomainVerificationCriterionId = Cylon.Domain.WorkItems.VerificationCriterionId;
using DomainVerificationMethod = Cylon.Domain.WorkItems.VerificationMethod;
using DomainWorkItemChildSpecification = Cylon.Domain.WorkItems.WorkItemChildSpecification;
using DomainWorkItemId = Cylon.Domain.WorkItems.WorkItemId;
using DomainWorkItemKind = Cylon.Domain.WorkItems.WorkItemKind;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;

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
            item.PlanId?.Value);

    public static DomainWorkItemStatus ToDomain(this ContractWorkItemStatus value) => (DomainWorkItemStatus)value;

    public static ContractWorkItemStatus ToContract(this DomainWorkItemStatus value) => (ContractWorkItemStatus)value;

    public static DomainWorkItemKind ToDomain(this ContractWorkItemKind value) => (DomainWorkItemKind)value;

    public static ContractWorkItemKind ToContract(this DomainWorkItemKind value) => (ContractWorkItemKind)value;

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

    public static Cylon.Domain.MutationContext ToDomain(this Cylon.Application.Contracts.MutationContext? context) =>
        context is null ? null! : new(new Cylon.Domain.WorkActors.WorkActorId(context.ActorId), context.Now);

    public static DomainVerificationCriterion? ToDomain(this ContractVerificationCriterion? criterion) =>
        criterion is null
            ? null
            : new DomainVerificationCriterion
            {
                Id = new DomainVerificationCriterionId(criterion.Id),
                Description = criterion.Description,
                VerificationMethod = criterion.VerificationMethod.ToDomain(),
                VerificationHint = criterion.VerificationHint
            };

    public static DomainWorkItemChildSpecification? ToDomain(this ContractWorkItemChildSpecification? specification) =>
        specification is null
            ? null
            : new DomainWorkItemChildSpecification(
                new DomainWorkItemId(specification.Id),
                new DomainWorkItemId(specification.ParentId),
                specification.Title,
                specification.Description,
                specification.Kind.ToDomain(),
                specification.Dependencies is null
                    ? null!
                    : Array.ConvertAll(specification.Dependencies, static id => new DomainWorkItemId(id)),
                specification.VerificationCriteria is null
                    ? null!
                    : Array.ConvertAll(specification.VerificationCriteria, static criterion => criterion.ToDomain()!));

    public static DomainReviewCriterionInput? ToDomain(this ContractReviewCriterionInput? input) =>
        input is null
            ? null
            : new DomainReviewCriterionInput(
                new DomainVerificationCriterionId(input.CriterionId),
                input.Passed);
}
