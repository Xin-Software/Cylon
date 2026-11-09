using Cylon.Application;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkActors;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using DomainMutationContext = Cylon.Domain.MutationContext;
using DomainWorkActorId = Cylon.Domain.WorkActors.WorkActorId;
using DomainWorkActorKind = Cylon.Domain.WorkActors.WorkActorKind;
using DomainWorkExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainWorkItemChildSpecification = Cylon.Domain.WorkItems.WorkItemChildSpecification;
using DomainWorkItemId = Cylon.Domain.WorkItems.WorkItemId;
using DomainWorkItemKind = Cylon.Domain.WorkItems.WorkItemKind;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;
using DomainVerificationCriterion = Cylon.Domain.WorkItems.VerificationCriterion;
using DomainVerificationCriterionId = Cylon.Domain.WorkItems.VerificationCriterionId;
using DomainVerificationMethod = Cylon.Domain.WorkItems.VerificationMethod;
using DomainWorkRecoveryDecision = Cylon.Domain.WorkReviews.WorkRecoveryDecision;
using DomainWorkReviewVerdict = Cylon.Domain.WorkReviews.WorkReviewVerdict;
using ContractVerificationCriterion = Cylon.Application.Contracts.WorkItems.VerificationCriterion;

namespace Cylon.Tests.Application.Contracts;

public sealed class ContractMappingsTests
{
    [Fact]
    public void EnumMappings_PreserveDefinedAndUndefinedNumericValues()
    {
        AssertEnumValues<WorkItemStatus, DomainWorkItemStatus>(value => value.ToDomain(), value => value.ToContract());
        AssertEnumValues<WorkItemKind, DomainWorkItemKind>(value => value.ToDomain(), value => value.ToContract());
        AssertEnumValues<VerificationMethod, DomainVerificationMethod>(value => value.ToDomain(), value => value.ToContract());
        AssertEnumValues<WorkActorKind, DomainWorkActorKind>(value => value.ToDomain(), value => value.ToContract());
        AssertEnumValues<WorkExecutionOutcome, DomainWorkExecutionOutcome>(value => value.ToDomain(), value => value.ToContract());
        AssertEnumValues<WorkReviewVerdict, DomainWorkReviewVerdict>(value => value.ToDomain(), value => value.ToContract());
        AssertEnumValues<WorkRecoveryDecision, DomainWorkRecoveryDecision>(value => value.ToDomain(), value => value.ToContract());
    }

    [Fact]
    public void SupportingTypes_ToDomain_PreserveValuesAndNullInvalidInputs()
    {
        var actorId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var itemId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var criterionId = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var now = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DomainMutationContext(new DomainWorkActorId(actorId), now), new MutationContext(actorId, now).ToDomain());

        var criterion = new ContractVerificationCriterion
        {
            Id = criterionId,
            Description = "Check",
            VerificationMethod = (VerificationMethod)999,
            VerificationHint = "Hint"
        }.ToDomain();
        Assert.Equal(new DomainVerificationCriterionId(criterionId), criterion!.Id);
        Assert.Equal("Check", criterion.Description);
        Assert.Equal((DomainVerificationMethod)999, criterion.VerificationMethod);
        Assert.Equal("Hint", criterion.VerificationHint);
        Assert.Null(((ContractVerificationCriterion?)null).ToDomain());

        var child = new WorkItemChildSpecification(
            Guid.Empty, itemId, "Child", "Description", (WorkItemKind)999, null!, null!).ToDomain();
        Assert.Equal(new DomainWorkItemId(Guid.Empty), child!.Id);
        Assert.Equal(new DomainWorkItemId(itemId), child.ParentId);
        Assert.Equal((DomainWorkItemKind)999, child.Kind);
        Assert.Null(child.Dependencies);
        Assert.Null(child.VerificationCriteria);
        Assert.Null(((WorkItemChildSpecification?)null).ToDomain());

        var input = new WorkReviewCriterionInput(Guid.Empty, true).ToDomain();
        Assert.Equal(new DomainVerificationCriterionId(Guid.Empty), input!.CriterionId);
        Assert.True(input.Passed);
        Assert.Null(((WorkReviewCriterionInput?)null).ToDomain());
    }

    [Fact]
    public void MutationContext_WhenNull_PreservesDomainValidationInput()
    {
        Assert.Null(((MutationContext?)null).ToDomain());
    }

    private static void AssertEnumValues<TContract, TDomain>(
        Func<TContract, TDomain> toDomain,
        Func<TDomain, TContract> toContract)
        where TContract : struct, Enum
        where TDomain : struct, Enum
    {
        Assert.Equal(Enum.GetNames<TDomain>(), Enum.GetNames<TContract>());
        foreach (var value in Enum.GetValues<TContract>().Append((TContract)Enum.ToObject(typeof(TContract), 999)))
        {
            var domain = toDomain(value);
            Assert.Equal(Convert.ToInt32(value), Convert.ToInt32(domain));
            Assert.Equal(value, toContract(domain));
        }
    }
}
