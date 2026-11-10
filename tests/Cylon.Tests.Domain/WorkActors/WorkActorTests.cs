using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkActors;

public class WorkActorTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_WithExplicitId_UsesIdInActorAndEvent(bool agent)
    {
        var id = new WorkActorId(Guid.Parse("33333333-3333-4333-8333-333333333333"));
        var result = agent
            ? WorkActorMutations.CreateAgent("Agent", new(Guid.NewGuid()), Context, id)
            : WorkActorMutations.CreateHuman("Human", Context, id);

        var (actor, events) = result.ToValueOrThrow();

        Assert.Equal(id, actor.Id);
        AssertActorEvent(Assert.IsType<WorkActorCreated>(Assert.Single(events)), actor);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_WithExplicitEmptyId_ReturnsValidationErrorWithoutActorOrEvents(bool agent)
    {
        var id = new WorkActorId(Guid.Empty);

        var result = agent
            ? WorkActorMutations.CreateAgent("Agent", new(Guid.NewGuid()), Context, id)
            : WorkActorMutations.CreateHuman("Human", Context, id);

        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void CreateHuman_WithValidValues_ReturnsActiveHumanAndCreatedEvent()
    {
        var (actor, events) = WorkActorMutations.CreateHuman("Human", Context).ToValueOrThrow();

        Assert.NotEqual(Guid.Empty, actor.Id.Value);
        Assert.Equal(WorkActorKind.Human, actor.Kind);
        Assert.Equal("Human", actor.DisplayName);
        Assert.Null(actor.ProfileId);
        Assert.True(actor.IsActive);
        Assert.Equal(1, actor.Version);
        var created = Assert.IsType<WorkActorCreated>(Assert.Single(events));
        AssertActorEvent(created, actor);
        Assert.Equal(WorkActorKind.Human, created.Kind);
        Assert.Equal("Human", created.DisplayName);
        Assert.Equal(Context.Now, created.OccurredAtUtc);
        Assert.True(created.IsActive);
        Assert.Null(created.ProfileId);
    }

    [Fact]
    public void CreateAgent_WithValidValues_ReturnsActiveAgentAndCreatedEvent()
    {
        var profileId = new AgentProfileId(Guid.Parse("00000000-0000-0000-0000-000000000020"));

        var (actor, events) = WorkActorMutations.CreateAgent("Agent", profileId, Context).ToValueOrThrow();

        Assert.NotEqual(Guid.Empty, actor.Id.Value);
        Assert.Equal(WorkActorKind.Agent, actor.Kind);
        Assert.Equal("Agent", actor.DisplayName);
        Assert.Equal(profileId, actor.ProfileId);
        Assert.True(actor.IsActive);
        var created = Assert.IsType<WorkActorCreated>(Assert.Single(events));
        AssertActorEvent(created, actor);
        Assert.Equal(WorkActorKind.Agent, created.Kind);
        Assert.Equal("Agent", created.DisplayName);
        Assert.Equal(Context.Now, created.OccurredAtUtc);
        Assert.True(created.IsActive);
        Assert.Equal(profileId, created.ProfileId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void CreateHuman_WithInvalidName_ReturnsValidationError(string? displayName)
    {
        var result = WorkActorMutations.CreateHuman(displayName!, Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void CreateAgent_WithInvalidName_ReturnsValidationError(string? displayName)
    {
        var result = WorkActorMutations.CreateAgent(
            displayName!, new AgentProfileId(Guid.NewGuid()), Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateAgent_WithInvalidProfileId_ReturnsValidationError(bool isDefault)
    {
        var profileId = isDefault ? default : new AgentProfileId(Guid.Empty);

        var result = WorkActorMutations.CreateAgent("Agent", profileId, Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_WithInvalidContext_ReturnsValidationErrorWithoutActorOrEvents(bool invalidTime)
    {
        var context = invalidTime ? Context with { Now = default } : Context with { ActorId = default };

        var result = WorkActorMutations.CreateHuman("Human", context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void Create_WithNullContext_ReturnsValidationErrorWithoutActorOrEvents()
    {
        var result = WorkActorMutations.CreateHuman("Human", null!);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CreateAgent_WithInvalidContext_ReturnsValidationErrorWithoutActorOrEvents(int invalidContext)
    {
        var context = invalidContext switch
        {
            0 => null!,
            1 => Context with { ActorId = default },
            _ => Context with { Now = default }
        };

        var result = WorkActorMutations.CreateAgent(
            "Agent", new AgentProfileId(Guid.NewGuid()), context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void New_WithInvalidIdentityOrProfileReference_ReturnsValidationError()
    {
        var validId = new WorkActorId(Guid.NewGuid());
        var profileId = new AgentProfileId(Guid.NewGuid());

        Assert.True(WorkActor.New(default, WorkActorKind.Human, "Human", null, 1, true).IsFailure);
        Assert.True(WorkActor.New(
            validId, WorkActorKind.Human, "Human", profileId, 1, true).IsFailure);
        Assert.True(WorkActor.New(
            validId, WorkActorKind.Agent, "Agent", null, 1, true).IsFailure);
        Assert.True(WorkActor.New(
            validId, WorkActorKind.Agent, "Agent", default, 1, true).IsFailure);
        Assert.True(WorkActor.New(
            validId, WorkActorKind.Agent, "Agent", new AgentProfileId(Guid.Empty), 1, true).IsFailure);
    }

    [Theory]
    [InlineData((WorkActorKind)0, 1)]
    [InlineData((WorkActorKind)(-1), 1)]
    [InlineData(WorkActorKind.Human, -1)]
    public void New_WithInvalidKindOrVersion_ReturnsValidationError(WorkActorKind kind, int version)
    {
        var result = WorkActor.New(new WorkActorId(Guid.NewGuid()), kind, "Human", null, version, true);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value);
    }

    [Fact]
    public void New_WithValidValues_RehydratesActor()
    {
        var id = new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000021"));
        var profileId = new AgentProfileId(Guid.Parse("00000000-0000-0000-0000-000000000022"));

        var actor = WorkActor.New(id, WorkActorKind.Agent, "Agent", profileId, 4, false).ToValueOrThrow();

        Assert.Equal(id, actor.Id);
        Assert.Equal(WorkActorKind.Agent, actor.Kind);
        Assert.Equal("Agent", actor.DisplayName);
        Assert.Equal(profileId, actor.ProfileId);
        Assert.False(actor.IsActive);
        Assert.Equal(4, actor.Version);
    }

    [Theory]
    [InlineData(WorkActorKind.Human)]
    [InlineData(WorkActorKind.Agent)]
    public void Deactivate_WithActiveActor_ReturnsDeactivatedEventAndUpdatesState(WorkActorKind kind)
    {
        AgentProfileId? profileId = kind == WorkActorKind.Agent ? new AgentProfileId(Guid.NewGuid()) : null;
        var actor = WorkActor.New(new WorkActorId(Guid.NewGuid()), kind, "Actor", profileId, 4, true)
            .ToValueOrThrow();
        var deactivationContext = Context with { Now = Context.Now.AddMinutes(1) };

        var (sameActor, events) = actor.Deactivate(deactivationContext).ToValueOrThrow();

        Assert.Same(actor, sameActor);
        Assert.False(actor.IsActive);
        Assert.Equal(5, actor.Version);
        var deactivated = Assert.IsType<WorkActorDeactivated>(Assert.Single(events));
        AssertActorEvent(deactivated, actor);
        Assert.Equal(kind, deactivated.Kind);
        Assert.Equal("Actor", deactivated.DisplayName);
        Assert.Equal(profileId, deactivated.ProfileId);
        Assert.Equal(deactivationContext.Now, deactivated.OccurredAtUtc);
    }

    [Fact]
    public void Deactivate_WhenAlreadyInactive_IsNoOp()
    {
        var actor = WorkActor.New(
            new WorkActorId(Guid.NewGuid()), WorkActorKind.Human, "Human", null, 2, false).ToValueOrThrow();

        var (sameActor, events) = actor.Deactivate(Context).ToValueOrThrow();

        Assert.Same(actor, sameActor);
        Assert.Empty(events);
        Assert.False(actor.IsActive);
        Assert.Equal(2, actor.Version);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public void Deactivate_WithInvalidContext_PreservesStateAndReturnsNoEvents(
        int invalidContext, bool isActive)
    {
        var actor = WorkActor.New(
            new WorkActorId(Guid.NewGuid()), WorkActorKind.Human, "Human", null, 1, isActive)
            .ToValueOrThrow();
        var context = invalidContext switch
        {
            0 => null!,
            1 => Context with { ActorId = default },
            _ => Context with { Now = default }
        };

        var result = actor.Deactivate(context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Equal(isActive, actor.IsActive);
        Assert.Equal(1, actor.Version);
        Assert.Equal(WorkActorKind.Human, actor.Kind);
        Assert.Equal("Human", actor.DisplayName);
        Assert.Null(actor.ProfileId);
    }

    [Fact]
    public void Deactivate_WithMaximumVersion_PreservesStateAndReturnsNoEvents()
    {
        var actor = WorkActor.New(
            new WorkActorId(Guid.NewGuid()), WorkActorKind.Human, "Human", null, int.MaxValue, true)
            .ToValueOrThrow();

        var result = actor.Deactivate(Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.True(actor.IsActive);
        Assert.Equal(int.MaxValue, actor.Version);
    }

    private static void AssertActorEvent(WorkDomainEvent domainEvent, WorkActor actor)
    {
        Assert.Equal(actor.Id.Value, domainEvent.AggregateId);
        Assert.Equal(nameof(WorkActor), domainEvent.AggregateType);
        Assert.Equal(Context.ActorId, domainEvent.ActorId);
        Assert.Equal(actor.Version, domainEvent.Version);
    }
}
