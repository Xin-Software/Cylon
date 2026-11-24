using Cylon.Application;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkActors;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using DomainMutationContext = Cylon.Domain.MutationContext;
using DomainAttributionKind = Cylon.Domain.AttributionKind;
using DomainAttributionSource = Cylon.Domain.AttributionSource;
using DomainCallerAttribution = Cylon.Domain.CallerAttribution;
using DomainWorkActorId = Cylon.Domain.WorkActors.WorkActorId;
using DomainWorkActorKind = Cylon.Domain.WorkActors.WorkActorKind;
using DomainWorkExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainWorkItemChildSpecification = Cylon.Domain.WorkItems.WorkItemChildSpecification;
using DomainWorkItemId = Cylon.Domain.WorkItems.WorkItemId;
using DomainWorkItemKind = Cylon.Domain.WorkItems.WorkItemKind;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;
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
        var domainContext = new MutationContext(actorId, now).ToDomain();
        Assert.Equal(new DomainMutationContext(new DomainWorkActorId(actorId), now), domainContext);
        Assert.Equal(new DomainWorkActorId(actorId), domainContext.LegacyActorId);
        Assert.Null(domainContext.Attribution);

        var contractCriterion = new ContractVerificationCriterion
        {
            Id = criterionId,
            Description = "Check",
            VerificationMethod = VerificationMethod.Manual,
            VerificationHint = "Hint"
        };
        var criterion = contractCriterion.ToDomain().Value!;
        Assert.Equal(new DomainVerificationCriterionId(criterionId), criterion.Id);
        Assert.Equal("Check", criterion.Description);
        Assert.Equal(DomainVerificationMethod.Manual, criterion.VerificationMethod);
        Assert.Equal("Hint", criterion.VerificationHint);
        Assert.True(((ContractVerificationCriterion?)null).ToDomain().IsFailure);
        Assert.True((contractCriterion with { VerificationMethod = (VerificationMethod)999 }).ToDomain().IsFailure);

        var childSpec = new WorkItemChildSpecification(
            Guid.Empty, itemId, "Child", "Description", (WorkItemKind)999, null!, []);
        var child = childSpec.ToDomain().Value!;
        Assert.Equal(new DomainWorkItemId(Guid.Empty), child.Id);
        Assert.Equal(new DomainWorkItemId(itemId), child.ParentId);
        Assert.Equal((DomainWorkItemKind)999, child.Kind);
        Assert.Null(child.Dependencies);
        Assert.Empty(child.VerificationCriteria);
        Assert.True((childSpec with { VerificationCriteria = null! }).ToDomain().IsFailure);

        var input = new WorkReviewCriterionInput(Guid.Empty, true).ToDomain();
        Assert.Equal(new DomainVerificationCriterionId(Guid.Empty), input!.CriterionId);
        Assert.True(input.Passed);
        Assert.Null(((WorkReviewCriterionInput?)null).ToDomain());
    }

    [Fact]
    public void CallerAttributionMappings_PreserveClaimsAndUnknownLegacyValues()
    {
        var caller = new CallerAttribution(AttributionKind.Agent, "copilot", AttributionSource.Caller);
        var domainCaller = caller.ToDomain();

        Assert.True(domainCaller.IsSuccess);
        var callerValue = domainCaller.Value!;
        Assert.Equal(DomainAttributionKind.Agent, callerValue.Kind);
        Assert.Equal("copilot", callerValue.Label);
        Assert.Equal(DomainAttributionSource.Caller, callerValue.Source);
        Assert.Equal(caller, callerValue.ToContract());

        var unknown = DomainCallerAttribution.UnknownLegacy();
        var contractUnknown = unknown.ToContract();
        Assert.Equal(AttributionKind.Unknown, contractUnknown.Kind);
        Assert.Null(contractUnknown.Label);
        Assert.Equal(AttributionSource.Legacy, contractUnknown.Source);
        Assert.Equal(unknown, contractUnknown.ToDomain().Value);
    }

    [Fact]
    public void CallerAttributionMappings_RejectInvalidCallerClaims()
    {
        Assert.True(new CallerAttribution(AttributionKind.Unknown, null, AttributionSource.Caller)
            .ToDomain().IsFailure);
        Assert.True(new CallerAttribution(AttributionKind.Agent, " ", AttributionSource.Caller)
            .ToDomain().IsFailure);
        Assert.True(new CallerAttribution(AttributionKind.Agent, null, default)
            .ToDomain().IsFailure);
        Assert.True(new CallerAttribution(AttributionKind.Agent, null, (AttributionSource)999)
            .ToDomain().IsFailure);
    }

    [Fact]
    public void MutationContext_ToDomain_PreservesCallerAttributionAndServerTime()
    {
        var attribution = new CallerAttribution(AttributionKind.Human, "operator", AttributionSource.Caller);
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var contractContext = MutationContext.ForCaller(attribution, now);

        var domainContext = contractContext.ToDomain();

        Assert.Equal(attribution.ToDomain().Value, domainContext.Attribution);
        Assert.Null(domainContext.LegacyActorId);
        Assert.Equal(now, domainContext.Now);
    }

    [Fact]
    public void MutationContext_WithCallerAttribution_RejectsLegacyActorUpdatesAndCannotReplaceAttribution()
    {
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var attribution = new CallerAttribution(AttributionKind.Human, null, AttributionSource.Caller);
        var callerContext = MutationContext.ForCaller(attribution, now);

        Assert.Throws<ArgumentException>(() => _ = callerContext with { ActorId = Guid.NewGuid() });
        Assert.Null(typeof(MutationContext).GetProperty(nameof(MutationContext.Attribution))!.SetMethod);
        Assert.Throws<ArgumentException>(() => MutationContext.ForCaller(
            attribution with { Source = AttributionSource.Legacy }, now));
        Assert.Throws<ArgumentException>(() => MutationContext.ForCaller(
            attribution with { Source = default }, now));
        Assert.Throws<ArgumentException>(() => MutationContext.ForCaller(
            attribution with { Kind = AttributionKind.Unknown }, now));
        Assert.Throws<ArgumentException>(() => MutationContext.ForCaller(
            attribution with { Label = " " }, now));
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
