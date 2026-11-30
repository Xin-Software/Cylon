using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using System.Text.Json;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class WorkItemMutationTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));

    private static readonly WorkItemId UpdatedDependency =
        new(Guid.Parse("00000000-0000-0000-0000-000000000004"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_WithValidValues_ReturnsWorkItemAndCreatedEvent(bool hasParent)
    {
        WorkItemId? parentId = hasParent
            ? new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000002"))
            : null;
        WorkItemId[] dependencies = [UpdatedDependency];
        VerificationCriterion[] criteria = [UpdatedCriteria()];

        var result = WorkItemMutations.Create(
            parentId, "New title", "New description", WorkItemKind.Design,
            dependencies.Select(id => id), criteria.Select(value => value), Graph(), Context);

        Assert.True(result.IsSuccess, result.Error?.Message);
        var (item, events) = result.ToValueOrThrow();
        Assert.NotEqual(Guid.Empty, item.Id.Value);
        Assert.Equal(parentId, item.ParentId);
        Assert.Equal("New title", item.Title);
        Assert.Equal("New description", item.Description);
        Assert.Equal(1, item.Version);
        Assert.Equal(WorkItemStatus.Backlog, item.Status);
        Assert.Equal(WorkItemKind.Design, item.Kind);
        Assert.Equal(dependencies, item.Dependencies);
        Assert.Equal(criteria, item.VerificationCriteria);
        Assert.Equal(Context.Now, item.CreatedAt);
        Assert.Null(item.UpdatedAt);
        Assert.Null(item.CurrentExecutionId);
        Assert.Equal(0, item.AttemptCount);
        var created = Assert.IsType<WorkItemCreated>(Assert.Single(events));
        AssertWorkEvent(created, item);
        Assert.Equal(item.ParentId, created.ParentId);
        Assert.Equal(item.Title, created.Title);
        Assert.Equal(item.Description, created.Description);
        Assert.Equal(item.Status, created.Status);
        Assert.Equal(item.Kind, created.Kind);
        Assert.Equal(item.Dependencies, created.Dependencies);
        Assert.Equal(item.VerificationCriteria, created.VerificationCriteria);
        Assert.Equal(item.CreatedAt, created.CreatedAt);
        Assert.Equal(item.UpdatedAt, created.UpdatedAt);
        Assert.Null(created.CurrentExecutionId);
        Assert.Equal(0, created.AttemptCount);
    }

    [Theory]
    [InlineData(null, "Description", WorkItemKind.General)]
    [InlineData("", "Description", WorkItemKind.General)]
    [InlineData(" ", "Description", WorkItemKind.General)]
    [InlineData("Title", null, WorkItemKind.General)]
    [InlineData("Title", "", WorkItemKind.General)]
    [InlineData("Title", " ", WorkItemKind.General)]
    [InlineData("Title", "Description", (WorkItemKind)(-1))]
    [InlineData("Title", "Description", (WorkItemKind)0)]
    public void Create_WithInvalidValues_ReturnsValidationErrorWithoutItemOrEvents(
        string? title, string? description, WorkItemKind kind)
    {
        var result = WorkItemMutations.Create(null, title!, description!, kind, [], [], Graph(), Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void Create_CopiesInputCollections()
    {
        WorkItemId[] dependencies = [UpdatedDependency];
        var criteria = UpdatedCriteria();
        VerificationCriterion[] verificationCriteria = [criteria];

        var (item, events) = WorkItemMutations.Create(
            null, "Title", "Description", WorkItemKind.General, dependencies, verificationCriteria, Graph(), Context)
            .ToValueOrThrow();
        var created = Assert.IsType<WorkItemCreated>(Assert.Single(events));
        dependencies[0] = new WorkItemId(Guid.Empty);
        verificationCriteria[0] = null!;

        Assert.Equal(UpdatedDependency, Assert.Single(item.Dependencies));
        Assert.Equal(criteria, Assert.Single(item.VerificationCriteria));
        Assert.Equal(UpdatedDependency, Assert.Single(created.Dependencies));
        Assert.Equal(criteria, Assert.Single(created.VerificationCriteria));
        Assert.NotSame(item.Dependencies, created.Dependencies);
        Assert.NotSame(item.VerificationCriteria, created.VerificationCriteria);
    }

    [Fact]
    public void Create_WithNullDependencies_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General, null!, [], Graph(), Context));
    }

    [Fact]
    public void Create_WithNullVerificationCriteria_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General, [], null!, Graph(), Context));
    }

    [Fact]
    public void CreatedWorkItem_IncreasesVersionOnlyOnItsFirstMutation()
    {
        var (item, _) = WorkItemMutations.Create(
            null, "Title", "Description", WorkItemKind.General, [], [], Graph(), Context).ToValueOrThrow();
        Assert.Equal(1, item.Version);

        Assert.True(item.SetTitle("Updated title", Context).IsSuccess);
        Assert.Equal(2, item.Version);
        Assert.True(item.SetDescription("Updated description", Context).IsSuccess);
        Assert.Equal(2, item.Version);
    }

    [Fact]
    public void Create_WithInvalidContext_ReturnsValidationErrorWithoutItemOrEvents()
    {
        var result = WorkItemMutations.Create(
            null, "Title", "Description", WorkItemKind.General, [], [], Graph(),
            Context with { ActorId = default });

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void Mutation_WithInvalidContext_PreservesStateAndReturnsNoEvents()
    {
        var item = NewItem();

        var error = AssertFailedMutation(
            item.SetTitle("Updated title", Context with { Now = default }), item, NewItem());

        Assert.Contains("time", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mutation_WithTimeBeforeCreation_PreservesStateAndReturnsNoEvents()
    {
        var item = NewItem();
        var earlyContext = Context with { Now = item.CreatedAt.AddTicks(-1) };

        AssertFailedMutation(item.SetTitle("Updated title", earlyContext), item, NewItem());
    }

    [Fact]
    public void Mutations_ReturnSpecificEventsWithOldAndNewValues()
    {
        var titleItem = NewItem();
        var titleEvent = Assert.IsType<WorkItemTitleChanged>(
            Assert.Single(titleItem.SetTitle("Updated title", Context).ToValueOrThrow().Item2));
        Assert.Equal("Original title", titleEvent.OldTitle);
        Assert.Equal("Updated title", titleEvent.NewTitle);

        var descriptionItem = NewItem();
        var descriptionEvent = Assert.IsType<WorkItemDescriptionChanged>(
            Assert.Single(descriptionItem.SetDescription("Updated description", Context).ToValueOrThrow().Item2));
        Assert.Equal("Original description", descriptionEvent.OldDescription);
        Assert.Equal("Updated description", descriptionEvent.NewDescription);

        var kindItem = NewItem();
        var kindEvent = Assert.IsType<WorkItemKindChanged>(
            Assert.Single(kindItem.SetKind(WorkItemKind.Design, Context).ToValueOrThrow().Item2));
        Assert.Equal(WorkItemKind.General, kindEvent.OldKind);
        Assert.Equal(WorkItemKind.Design, kindEvent.NewKind);

        var statusItem = NewItem();
        var statusEvent = Assert.IsType<WorkItemMarkedReady>(
            Assert.Single(statusItem.MarkReady(Context).ToValueOrThrow().Item2));
        Assert.Equal(WorkItemStatus.Backlog, statusEvent.OldStatus);
        Assert.Equal(WorkItemStatus.Ready, statusEvent.NewStatus);

        AssertWorkEvent(titleEvent, titleItem);
        AssertWorkEvent(descriptionEvent, descriptionItem);
        AssertWorkEvent(kindEvent, kindItem);
        AssertWorkEvent(statusEvent, statusItem);
    }

    [Fact]
    public void CollectionMutationEvents_DefensivelyCopyOldAndNewValues()
    {
        var item = NewItem();
        var oldDependencies = item.Dependencies;
        WorkItemId[] newDependencies = [UpdatedDependency];
        var dependenciesEvent = Assert.IsType<WorkItemDependenciesChanged>(
            Assert.Single(item.SetDependencies(newDependencies, Graph(), Context).ToValueOrThrow().Item2));
        AssertWorkEvent(dependenciesEvent, item);
        oldDependencies[0] = new WorkItemId(Guid.Empty);
        newDependencies[0] = new WorkItemId(Guid.Empty);
        item.Dependencies[0] = new WorkItemId(Guid.Empty);

        Assert.Equal(new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000003")),
            Assert.Single(dependenciesEvent.OldDependencies));
        Assert.Equal(UpdatedDependency, Assert.Single(dependenciesEvent.NewDependencies));
        Assert.NotSame(oldDependencies, dependenciesEvent.OldDependencies);
        Assert.NotSame(item.Dependencies, dependenciesEvent.NewDependencies);

        var criteriaItem = NewItem();
        var oldCriteria = criteriaItem.VerificationCriteria;
        var newCriteria = new[] { UpdatedCriteria() };
        var criteriaEvent = Assert.IsType<WorkItemVerificationCriteriaChanged>(
            Assert.Single(criteriaItem.SetVerificationCriteria(newCriteria, Context).ToValueOrThrow().Item2));
        AssertWorkEvent(criteriaEvent, criteriaItem);
        oldCriteria[0] = UpdatedCriteria();
        newCriteria[0] = null!;
        criteriaItem.VerificationCriteria[0] = null!;

        Assert.Equal("Original criteria", Assert.Single(criteriaEvent.OldVerificationCriteria).Description);
        Assert.Equal(UpdatedCriteria(), Assert.Single(criteriaEvent.NewVerificationCriteria));
        Assert.NotSame(oldCriteria, criteriaEvent.OldVerificationCriteria);
        Assert.NotSame(criteriaItem.VerificationCriteria, criteriaEvent.NewVerificationCriteria);
    }

    [Fact]
    public void CreatedEvent_PropertyArrayChangesDoNotAlterSerializedSnapshot()
    {
        var criterion = UpdatedCriteria();
        var (_, events) = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [UpdatedDependency], [criterion], Graph(), Context).ToValueOrThrow();
        var created = Assert.IsType<WorkItemCreated>(Assert.Single(events));

        created.Dependencies[0] = default;
        created.VerificationCriteria[0] = null!;

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(created));
        Assert.Equal(new[] { UpdatedDependency },
            JsonSerializer.Deserialize<WorkItemId[]>(json.RootElement.GetProperty("Dependencies")));
        Assert.Equal(new[] { criterion },
            JsonSerializer.Deserialize<VerificationCriterion[]>(json.RootElement.GetProperty("VerificationCriteria")));
    }

    [Fact]
    public void DependenciesChanged_PropertyArrayChangesDoNotAlterSerializedSnapshot()
    {
        var item = NewItem();
        var oldDependency = Assert.Single(item.Dependencies);
        var change = Assert.IsType<WorkItemDependenciesChanged>(
            Assert.Single(item.SetDependencies([UpdatedDependency], Graph(), Context).ToValueOrThrow().Item2));

        change.OldDependencies[0] = default;
        change.NewDependencies[0] = default;

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(change));
        Assert.Equal(new[] { oldDependency },
            JsonSerializer.Deserialize<WorkItemId[]>(json.RootElement.GetProperty("OldDependencies")));
        Assert.Equal(new[] { UpdatedDependency },
            JsonSerializer.Deserialize<WorkItemId[]>(json.RootElement.GetProperty("NewDependencies")));
    }

    [Fact]
    public void VerificationCriteriaChanged_PropertyArrayChangesDoNotAlterSerializedSnapshot()
    {
        var item = NewItem();
        var oldCriterion = Assert.Single(item.VerificationCriteria);
        var newCriterion = UpdatedCriteria();
        var change = Assert.IsType<WorkItemVerificationCriteriaChanged>(
            Assert.Single(item.SetVerificationCriteria([newCriterion], Context).ToValueOrThrow().Item2));

        change.OldVerificationCriteria[0] = null!;
        change.NewVerificationCriteria[0] = null!;

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(change));
        Assert.Equal(new[] { oldCriterion },
            JsonSerializer.Deserialize<VerificationCriterion[]>(json.RootElement.GetProperty("OldVerificationCriteria")));
        Assert.Equal(new[] { newCriterion },
            JsonSerializer.Deserialize<VerificationCriterion[]>(json.RootElement.GetProperty("NewVerificationCriteria")));
    }

    [Theory]
    [InlineData("Updated title")]
    [InlineData("Original title")]
    public void SetTitle_CommitsOnlyTitleAndVersion_AndReturnsSpecificEvent(string title)
    {
        var item = NewItem();

        if (title == item.Title)
            AssertNoOpMutation(item.SetTitle(title, Context), item);
        else
            AssertSuccessfulMutation(item.SetTitle(title, Context), item, NewItem(title: title, version: 2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void SetTitle_WithInvalidValue_PreservesStateAndReturnsNoEvents(string? title)
    {
        var item = NewItem();

        AssertFailedMutation(item.SetTitle(title!, Context), item, NewItem());
    }

    [Theory]
    [InlineData("Updated description")]
    [InlineData("Original description")]
    public void SetDescription_CommitsOnlyDescriptionAndVersion_AndReturnsSpecificEvent(string description)
    {
        var item = NewItem();

        if (description == item.Description)
            AssertNoOpMutation(item.SetDescription(description, Context), item);
        else
            AssertSuccessfulMutation(
                item.SetDescription(description, Context), item, NewItem(description: description, version: 2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void SetDescription_WithInvalidValue_PreservesStateAndReturnsNoEvents(string? description)
    {
        var item = NewItem();

        AssertFailedMutation(item.SetDescription(description!, Context), item, NewItem());
    }

    [Theory]
    [InlineData(WorkItemKind.General)]
    [InlineData(WorkItemKind.Discovery)]
    [InlineData(WorkItemKind.Design)]
    [InlineData(WorkItemKind.Implementation)]
    [InlineData(WorkItemKind.Documentation)]
    public void SetKind_CommitsOnlyKindAndVersion_AndReturnsSpecificEvent(WorkItemKind kind)
    {
        var item = NewItem();

        if (kind == item.Kind)
            AssertNoOpMutation(item.SetKind(kind, Context), item);
        else
            AssertSuccessfulMutation(item.SetKind(kind, Context), item, NewItem(kind: kind, version: 2));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(100)]
    public void SetKind_WithInvalidValue_PreservesStateAndReturnsNoEvents(int kind)
    {
        var item = NewItem();

        AssertFailedMutation(item.SetKind((WorkItemKind)kind, Context), item, NewItem());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetDependencies_MaterializesValuesOrEmptySequence_AndReturnsSpecificEvent(bool empty)
    {
        var item = NewItem();
        WorkItemId[] dependencies = empty ? [] : [UpdatedDependency];

        AssertSuccessfulMutation(
            item.SetDependencies(dependencies.Select(id => id), Graph(), Context), item,
            NewItem(dependencies: dependencies, version: 2));
    }

    [Fact]
    public void SetDependencies_WithUnchangedValues_EmitsNoEventAndDoesNotChangeState()
    {
        var item = NewItem();

        AssertNoOpMutation(item.SetDependencies(item.Dependencies, Graph(), Context), item);
    }

    [Fact]
    public void SetDependencies_CopiesInputArray()
    {
        var item = NewItem();
        WorkItemId[] dependencies = [UpdatedDependency];
        AssertSuccessfulMutation(
            item.SetDependencies(dependencies, Graph(), Context), item, NewItem(dependencies: [UpdatedDependency], version: 2));

        dependencies[0] = new WorkItemId(Guid.Empty);

        Assert.Equal(UpdatedDependency, Assert.Single(item.Dependencies));
    }

    [Fact]
    public void SetDependencies_WithNullInput_ThrowsWithoutChangingState()
    {
        var item = NewItem();

        Assert.Throws<ArgumentNullException>(() => item.SetDependencies(null!, Graph(), Context));

        AssertState(item, NewItem());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetVerificationCriteria_MaterializesValuesOrEmptySequence_AndReturnsSpecificEvent(bool empty)
    {
        var item = NewItem();
        VerificationCriterion[] criteria = empty ? [] : [UpdatedCriteria()];

        AssertSuccessfulMutation(
            item.SetVerificationCriteria(criteria.Select(value => value), Context), item,
            NewItem(verificationCriteria: criteria, version: 2));
    }

    [Fact]
    public void SetVerificationCriteria_WithUnchangedValues_EmitsNoEventAndDoesNotChangeState()
    {
        var item = NewItem();

        AssertNoOpMutation(item.SetVerificationCriteria(item.VerificationCriteria, Context), item);
    }

    [Fact]
    public void SetVerificationCriteria_CopiesInputArray()
    {
        var item = NewItem();
        var criteria = UpdatedCriteria();
        VerificationCriterion[] verificationCriteria = [criteria];
        AssertSuccessfulMutation(
            item.SetVerificationCriteria(verificationCriteria, Context), item,
            NewItem(verificationCriteria: [criteria], version: 2));

        verificationCriteria[0] = null!;

        Assert.Equal(criteria, Assert.Single(item.VerificationCriteria));
    }

    [Fact]
    public void SetVerificationCriteria_WithNullInput_ThrowsWithoutChangingState()
    {
        var item = NewItem();

        Assert.Throws<ArgumentNullException>(() => item.SetVerificationCriteria(null!, Context));

        AssertState(item, NewItem());
    }

    [Theory]
    [MemberData(nameof(StatusTransitions))]
    public void InternalTransitionStatus_EnforcesLifecycleRules(
        WorkItemStatus currentStatus, WorkItemStatus nextStatus, bool allowed)
    {
        var item = NewItem(status: currentStatus);

        var result = item.TransitionStatus(nextStatus, Context);
        allowed = allowed && (currentStatus is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview)
            == (nextStatus is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview);

        if (allowed)
        {
            if (nextStatus == currentStatus)
                AssertNoOpMutation(result, item);
            else
                AssertSuccessfulMutation(result, item, NewItem(status: nextStatus, version: 2));
        }
        else
        {
            var error = AssertFailedMutation(result, item, NewItem(status: currentStatus));
            if (currentStatus is WorkItemStatus.Done or WorkItemStatus.Cancelled)
                Assert.Equal($"Cannot edit a {currentStatus} work item.", error.Message);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(100)]
    public void InternalTransitionStatus_WithInvalidValue_PreservesStateAndReturnsNoEvents(int status)
    {
        var item = NewItem();

        AssertFailedMutation(item.TransitionStatus((WorkItemStatus)status, Context), item, NewItem());
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public void SetTitle_RejectsTerminalAndExecutionStatusesAndAllowsOtherStatuses(WorkItemStatus status)
    {
        var item = NewItem(status: status);

        if (status is WorkItemStatus.Done or WorkItemStatus.Cancelled
            or WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview)
            AssertFailedMutation(item.SetTitle("Updated title", Context), item, NewItem(status: status));
        else
            AssertSuccessfulMutation(
                item.SetTitle("Updated title", Context), item, NewItem(title: "Updated title", status: status, version: 2));
    }

    [Theory]
    [InlineData(WorkItemStatus.Done, false)]
    [InlineData(WorkItemStatus.Done, true)]
    [InlineData(WorkItemStatus.Cancelled, false)]
    [InlineData(WorkItemStatus.Cancelled, true)]
    public void TerminalItems_RejectEveryEditIncludingNoOps(WorkItemStatus status, bool noOp)
    {
        var item = NewItem(status: status);
        var before = NewItem(status: status);
        AssertFailedMutation(item.SetTitle(noOp ? item.Title : "Changed", Context), item, before);
        AssertFailedMutation(item.SetDescription(noOp ? item.Description : "Changed", Context), item, before);
        AssertFailedMutation(item.SetKind(noOp ? item.Kind : WorkItemKind.Design, Context), item, before);
        AssertFailedMutation(item.TransitionStatus(noOp ? status : WorkItemStatus.Ready, Context), item, before);
        AssertFailedMutation(item.SetDependencies(noOp ? item.Dependencies : [], Graph(), Context), item, before);
        AssertFailedMutation(item.SetVerificationCriteria(noOp ? item.VerificationCriteria : [], Context), item, before);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("self")]
    public void InvalidDependencies_RejectEditsWithoutStateOrEvents(string invalid)
    {
        var item = NewItem();
        WorkItemId[] dependencies = invalid switch
        {
            "empty" => [default],
            "duplicate" => [UpdatedDependency, UpdatedDependency],
            _ => [item.Id]
        };
        AssertFailedMutation(item.SetDependencies(dependencies, Graph(), Context), item, NewItem());
        Assert.True(WorkItem.New(item.Id, item.ParentId, item.Title, item.Description, item.Version,
            item.Status, item.Kind, dependencies, [], item.CreatedAt, null, null, 0).IsFailure);
        if (invalid != "self")
        {
            var creation = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
                dependencies, [], Graph(), Context);
            Assert.True(creation.IsFailure);
            Assert.Null(creation.Value.Item1);
            Assert.Null(creation.Value.Item2);
        }
    }

    [Theory]
    [InlineData(WorkItemStatus.Done)]
    [InlineData(WorkItemStatus.Cancelled)]
    public void TerminalItems_RejectNullCollectionsBeforeMaterialization(WorkItemStatus status)
    {
        var item = NewItem(status: status);
        AssertFailedMutation(item.SetDependencies(null!, Graph(), Context), item, NewItem(status: status));
        AssertFailedMutation(item.SetVerificationCriteria(null!, Context), item, NewItem(status: status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidCriterionIds_RejectCreationAndEditsWithoutStateOrEvents(bool duplicate)
    {
        var item = NewItem();
        var criterion = UpdatedCriteria();
        VerificationCriterion[] criteria = duplicate ? [criterion, criterion] : [null!];
        AssertFailedMutation(item.SetVerificationCriteria(criteria, Context), item, NewItem());
        var result = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General, [], criteria, Graph(), Context);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void RehydrationAndPublicArrays_CannotChangeAggregateState()
    {
        WorkItemId[] dependencies = [UpdatedDependency];
        VerificationCriterion[] criteria = [UpdatedCriteria()];
        var item = NewItem(dependencies: dependencies, verificationCriteria: criteria);
        dependencies[0] = default;
        criteria[0] = null!;
        item.Dependencies[0] = default;
        item.VerificationCriteria[0] = null!;
        Assert.Equal(UpdatedDependency, Assert.Single(item.Dependencies));
        Assert.Equal(UpdatedCriteria(), Assert.Single(item.VerificationCriteria));
    }

    [Fact]
    public void StatePreparationAndCurrentStateProtectCollections()
    {
        var item = NewItem();
        WorkItemId[] dependencies = [UpdatedDependency];
        VerificationCriterion[] criteria = [UpdatedCriteria()];
        var transition = item.PrepareState(item.CurrentState with
        {
            Dependencies = dependencies,
            VerificationCriteria = criteria,
            UpdatedAt = Context.Now
        }).ToValueOrThrow();
        dependencies[0] = default;
        criteria[0] = null!;

        Assert.Throws<NotSupportedException>(() =>
            ((IList<WorkItemId>)transition.Proposed.Dependencies)[0] = default);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<VerificationCriterion>)transition.Proposed.VerificationCriteria)[0] = null!);
        transition.Apply();

        Assert.Throws<NotSupportedException>(() =>
            ((IList<WorkItemId>)item.CurrentState.Dependencies)[0] = default);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<VerificationCriterion>)item.CurrentState.VerificationCriteria)[0] = null!);
        Assert.Equal(UpdatedDependency, Assert.Single(item.Dependencies));
        Assert.Equal(UpdatedCriteria(), Assert.Single(item.VerificationCriteria));
    }

    [Fact]
    public void SequentialStatusOnlyUpdates_CannotBypassExecutionMetadata()
    {
        var item = NewItem();
        AssertSuccessfulMutation(
            item.TransitionStatus(WorkItemStatus.Ready, Context), item,
            NewItem(status: WorkItemStatus.Ready, version: 2));
        AssertFailedMutation(
            item.TransitionStatus(WorkItemStatus.Done, Context), item,
            NewItem(status: WorkItemStatus.Ready, version: 2, updatedAt: Context.Now));
        AssertFailedMutation(
            item.TransitionStatus(WorkItemStatus.InProgress, Context), item,
            NewItem(status: WorkItemStatus.Ready, version: 2, updatedAt: Context.Now));
        AssertFailedMutation(
            item.TransitionStatus(WorkItemStatus.AwaitingReview, Context), item,
            NewItem(status: WorkItemStatus.Ready, version: 2, updatedAt: Context.Now));
        AssertFailedMutation(
            item.TransitionStatus(WorkItemStatus.Done, Context), item,
            NewItem(status: WorkItemStatus.Ready, version: 2, updatedAt: Context.Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(41)]
    [InlineData(int.MaxValue - 1)]
    public void SuccessfulCommits_IncreaseVersionOnlyOncePerInstance(int initialVersion)
    {
        var item = NewItem(version: initialVersion);
        var version = initialVersion + 1;
        Assert.Equal(initialVersion, item.Version);

        AssertSuccessfulMutation(
            item.SetTitle("First edit", Context), item, NewItem(title: "First edit", version: version));
        AssertSuccessfulMutation(
            item.SetDescription("Second edit", Context), item,
            NewItem(title: "First edit", description: "Second edit", version: version));
        AssertNoOpMutation(item.SetDescription(item.Description, Context), item);
    }

    [Fact]
    public void FailedCommits_BeforeAndAfterTheFirstSuccess_DoNotIncreaseVersion()
    {
        var item = NewItem(version: 41);
        AssertFailedMutation(item.SetTitle("", Context), item, NewItem(version: 41));
        AssertSuccessfulMutation(item.SetTitle("First edit", Context), item, NewItem(title: "First edit", version: 42));
        AssertFailedMutation(
            item.SetTitle("", Context), item, NewItem(title: "First edit", version: 42, updatedAt: Context.Now));
        AssertSuccessfulMutation(
            item.SetDescription("Second edit", Context), item,
            NewItem(title: "First edit", description: "Second edit", version: 42));
    }

    [Fact]
    public void EachInstance_IncreasesFromItsOwnInitialVersion()
    {
        var first = NewItem(version: 41);
        var second = NewItem(version: 41);
        AssertSuccessfulMutation(first.SetTitle("First edit", Context), first, NewItem(title: "First edit", version: 42));
        AssertSuccessfulMutation(second.SetTitle("Second edit", Context), second, NewItem(title: "Second edit", version: 42));

        var nextInstance = NewItem(version: first.Version);

        AssertSuccessfulMutation(
            nextInstance.SetTitle("Next edit", Context), nextInstance, NewItem(title: "Next edit", version: 43));
    }

    [Fact]
    public void FirstCommit_AtMaximumVersion_ReturnsValidationErrorWithoutChangingState()
    {
        var item = NewItem(version: int.MaxValue);

        var error = AssertFailedMutation(item.SetTitle("Updated title", Context), item, NewItem(version: int.MaxValue));

        Assert.Equal("The work item version cannot be increased further.", error.Message);
    }

    public static TheoryData<WorkItemStatus, WorkItemStatus, bool> StatusTransitions()
    {
        (WorkItemStatus Current, WorkItemStatus Next)[] allowedTransitions =
        [
            (WorkItemStatus.Backlog, WorkItemStatus.Ready),
            (WorkItemStatus.Backlog, WorkItemStatus.Cancelled),
            (WorkItemStatus.Ready, WorkItemStatus.InProgress),
            (WorkItemStatus.Ready, WorkItemStatus.Cancelled),
            (WorkItemStatus.InProgress, WorkItemStatus.AwaitingReview),
            (WorkItemStatus.InProgress, WorkItemStatus.Blocked),
            (WorkItemStatus.InProgress, WorkItemStatus.Cancelled),
            (WorkItemStatus.AwaitingReview, WorkItemStatus.Rejected),
            (WorkItemStatus.AwaitingReview, WorkItemStatus.Done),
            (WorkItemStatus.AwaitingReview, WorkItemStatus.Ready),
            (WorkItemStatus.AwaitingReview, WorkItemStatus.Blocked),
            (WorkItemStatus.AwaitingReview, WorkItemStatus.Cancelled),
            (WorkItemStatus.Rejected, WorkItemStatus.InProgress),
            (WorkItemStatus.Rejected, WorkItemStatus.Cancelled),
            (WorkItemStatus.Blocked, WorkItemStatus.Ready),
            (WorkItemStatus.Blocked, WorkItemStatus.Cancelled)
        ];
        var data = new TheoryData<WorkItemStatus, WorkItemStatus, bool>();
        foreach (var current in Enum.GetValues<WorkItemStatus>())
        {
            foreach (var next in Enum.GetValues<WorkItemStatus>())
                data.Add(current, next, current is not (WorkItemStatus.Done or WorkItemStatus.Cancelled)
                    && (current == next || allowedTransitions.Contains((current, next))));
        }
        return data;
    }

    public static TheoryData<WorkItemStatus> Statuses()
    {
        var data = new TheoryData<WorkItemStatus>();
        foreach (var status in Enum.GetValues<WorkItemStatus>())
            data.Add(status);
        return data;
    }

    private static VerificationCriterion UpdatedCriteria() => VerificationCriterion.New(new VerificationCriterionId(Guid.Parse("00000000-0000-0000-0000-000000000020")), "Updated criteria", VerificationMethod.Automated).ToValueOrThrow();

    private static WorkItemDependencyGraph Graph() => new(
        new[] { UpdatedDependency, new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000003")) }
            .Select(id => WorkItem.New(id, null, "Dependency", "Description", 1, WorkItemStatus.Backlog,
                WorkItemKind.General, [], [], Context.Now, null, null, 0).ToValueOrThrow()));

    private static WorkItem NewItem(
        string title = "Original title",
        string description = "Original description",
        int version = 1,
        WorkItemStatus status = WorkItemStatus.Backlog,
        WorkItemKind kind = WorkItemKind.General,
        WorkItemId[]? dependencies = null,
        VerificationCriterion[]? verificationCriteria = null,
        DateTimeOffset? updatedAt = null) =>
        WorkItem.New(
            id: new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000001")),
            parentId: new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000002")),
            title: title,
            description: description,
            version: version,
            status: status,
            kind: kind,
            dependencies: dependencies ?? [new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000003"))],
            verificationCriteria: verificationCriteria ?? [VerificationCriterion.New(new VerificationCriterionId(Guid.Parse("00000000-0000-0000-0000-000000000021")), "Original criteria", VerificationMethod.Manual).ToValueOrThrow()],
            createdAt: new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero),
            updatedAt: updatedAt,
            currentExecutionId: status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview
                ? new WorkExecutionId(Guid.Parse("00000000-0000-0000-0000-000000000030")) : null,
            attemptCount: status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? 1 : 0
        ).ToValueOrThrow();

    private static void AssertSuccessfulMutation(
        Result<(WorkItem, Event[])> result, WorkItem item, WorkItem expected)
    {
        Assert.True(result.IsSuccess, result.Error?.Message);
        var (returnedItem, events) = result.ToValueOrThrow();
        Assert.Same(item, returnedItem);
        AssertWorkEvent(Assert.IsAssignableFrom<WorkDomainEvent>(Assert.Single(events)), item);
        AssertState(item, expected, compareUpdatedAt: false);
        Assert.Equal(Context.Now, item.UpdatedAt);
    }

    private static void AssertNoOpMutation(Result<(WorkItem, Event[])> result, WorkItem item)
    {
        var before = NewItem(
            item.Title, item.Description, item.Version, item.Status, item.Kind,
            item.Dependencies.ToArray(), item.VerificationCriteria.ToArray(), item.UpdatedAt);
        var updatedAt = item.UpdatedAt;
        Assert.True(result.IsSuccess, result.Error?.Message);
        var (returnedItem, events) = result.ToValueOrThrow();
        Assert.Same(item, returnedItem);
        Assert.Empty(events);
        AssertState(item, before);
        Assert.Equal(updatedAt, item.UpdatedAt);
    }

    private static void AssertWorkEvent(WorkDomainEvent workEvent, WorkItem item)
    {
        Assert.Equal(item.Id.Value, workEvent.AggregateId);
        Assert.Equal(nameof(WorkItem), workEvent.AggregateType);
        Assert.Equal(Context.ActorId, workEvent.ActorId);
        Assert.Equal(item.Version, workEvent.Version);
        Assert.Equal(Context.Now, workEvent.OccurredAtUtc);
    }

    private static ValidationError AssertFailedMutation(
        Result<(WorkItem, Event[])> result, WorkItem item, WorkItem expected)
    {
        Assert.True(result.IsFailure);
        var error = Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        AssertState(item, expected);
        return error;
    }

    private static void AssertState(WorkItem actual, WorkItem expected, bool compareUpdatedAt = true)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.ParentId, actual.ParentId);
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.CurrentExecutionId, actual.CurrentExecutionId);
        Assert.Equal(expected.AttemptCount, actual.AttemptCount);
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.Dependencies, actual.Dependencies);
        Assert.Equal(expected.VerificationCriteria, actual.VerificationCriteria);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        if (compareUpdatedAt)
            Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
    }
}