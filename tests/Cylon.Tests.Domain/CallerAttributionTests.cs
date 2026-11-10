using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain;

public sealed class CallerAttributionTests
{
    [Theory]
    [InlineData(AttributionKind.Human, null)]
    [InlineData(AttributionKind.Human, " operator ")]
    [InlineData(AttributionKind.Agent, null)]
    [InlineData(AttributionKind.Agent, "copilot")]
    public void CreateCaller_WithHumanOrAgentAndOptionalLabel_PreservesClaim(
        AttributionKind kind, string? label)
    {
        var result = CallerAttribution.CreateCaller(kind, label);

        Assert.True(result.IsSuccess);
        Assert.Equal(kind, result.Value!.Kind);
        Assert.Equal(label, result.Value.Label);
        Assert.Equal(AttributionSource.Caller, result.Value.Source);
    }

    [Theory]
    [InlineData(AttributionKind.Unknown)]
    [InlineData((AttributionKind)999)]
    public void CreateCaller_WithUnsupportedKind_ReturnsValidationFailure(AttributionKind kind)
    {
        var result = CallerAttribution.CreateCaller(kind, null);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void CreateCaller_WithBlankLabel_ReturnsValidationFailure(string label)
    {
        var result = CallerAttribution.CreateCaller(AttributionKind.Agent, label);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    [Fact]
    public void UnknownLegacy_PreservesUnknownWithoutInventingRoleOrLabel()
    {
        var attribution = CallerAttribution.UnknownLegacy();

        Assert.Equal(AttributionKind.Unknown, attribution.Kind);
        Assert.Null(attribution.Label);
        Assert.Equal(AttributionSource.Legacy, attribution.Source);
    }

    [Fact]
    public void MutationContext_WithCallerAttribution_PreservesAttributionAndServerTime()
    {
        var attribution = CallerAttribution.CreateCaller(AttributionKind.Agent, "copilot").Value!;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var context = MutationContext.ForCaller(attribution, now);

        Assert.Same(attribution, context.Attribution);
        Assert.Null(context.LegacyActorId);
        Assert.Equal(now, context.Now);
    }

    [Fact]
    public void MutationContext_WithLegacyAttribution_RejectsHistoricalClaim()
    {
        var historical = CallerAttribution.UnknownLegacy();

        Assert.Throws<ArgumentException>(() => MutationContext.ForCaller(
            historical, new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void MutationContext_WithCallerAttribution_RejectsLegacyActorAndCannotReplaceAttribution()
    {
        var attribution = CallerAttribution.CreateCaller(AttributionKind.Agent, "copilot").Value!;
        var context = MutationContext.ForCaller(
            attribution, new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero));

        Assert.Throws<ArgumentException>(() => _ = context with
        {
            ActorId = new WorkActorId(Guid.NewGuid())
        });
        Assert.Null(typeof(MutationContext).GetProperty(nameof(MutationContext.Attribution))!.SetMethod);
        Assert.Throws<ArgumentException>(() => MutationContext.ForCaller(
            CallerAttribution.UnknownLegacy(), context.Now));
    }

    [Fact]
    public void WorkDomainEvent_StoresCallerAttributionWithoutLegacyActorIdentity()
    {
        var attribution = CallerAttribution.CreateCaller(AttributionKind.Agent, "copilot").Value!;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var domainEvent = new TestDomainEvent(attribution, now);

        Assert.Null(domainEvent.LegacyActorId);
        Assert.Equal(attribution, domainEvent.Attribution);
        Assert.Equal(now, domainEvent.OccurredAtUtc);
        Assert.Throws<InvalidOperationException>(() => _ = domainEvent.ActorId);
    }

    [Fact]
    public void WorkDomainEvent_WithLegacyActor_DoesNotManufactureCallerAttribution()
    {
        var actorId = new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var domainEvent = new TestDomainEvent(actorId, now);

        Assert.Equal(actorId, domainEvent.LegacyActorId);
        Assert.Null(domainEvent.Attribution);
        Assert.Equal(now, domainEvent.OccurredAtUtc);
    }

    private sealed record TestDomainEvent : WorkDomainEvent
    {
        public TestDomainEvent(CallerAttribution attribution, DateTimeOffset occurredAtUtc)
            : base(Guid.Parse("00000000-0000-0000-0000-000000000001"),
                nameof(TestDomainEvent), attribution, 1, occurredAtUtc)
        {
        }

        public TestDomainEvent(WorkActorId actorId, DateTimeOffset occurredAtUtc)
            : base(Guid.Parse("00000000-0000-0000-0000-000000000001"),
                nameof(TestDomainEvent), actorId, 1, occurredAtUtc)
        {
        }
    }
}
