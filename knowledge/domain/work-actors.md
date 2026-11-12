---
type: Domain Aggregate
title: Work actors
description: Human and agent WorkActor aggregates, immutable AgentProfile configuration, and audit events.
resource: ../../src/Cylon.Domain/WorkActors/
tags: [domain, work-actors, agents]
status: draft
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:25:36Z }
sources:
  - id: actor
    resource: ../../src/Cylon.Domain/WorkActors/WorkActor.cs
    title: WorkActor.cs
  - id: actor-mutations
    resource: ../../src/Cylon.Domain/WorkActors/WorkActorMutations.cs
    title: WorkActorMutations.cs
  - id: actor-events
    resource: ../../src/Cylon.Domain/WorkActors/WorkActorEvents.cs
    title: WorkActorEvents.cs
  - id: profile
    resource: ../../src/Cylon.Domain/WorkActors/AgentProfile.cs
    title: AgentProfile.cs
  - id: profile-mutations
    resource: ../../src/Cylon.Domain/WorkActors/AgentProfileMutations.cs
    title: AgentProfileMutations.cs
  - id: profile-events
    resource: ../../src/Cylon.Domain/WorkActors/AgentProfileEvents.cs
    title: AgentProfileEvents.cs
  - id: context
    resource: ../../src/Cylon.Domain/MutationContext.cs
    title: MutationContext.cs
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkActors/
    title: Work actor tests
  - id: creation-handler
    resource: ../../src/Cylon.Application/WorkActors/CreateWorkActorHandler.cs
    title: Actor creation command handler
  - id: default-handler
    resource: ../../src/Cylon.Application/WorkActors/EnsureDefaultHumanHandler.cs
    title: Default Human command handler
  - id: read-handler
    resource: ../../src/Cylon.Application/WorkActors/GetWorkActorHandler.cs
    title: Actor read handler
  - id: endpoints
    resource: ../../src/Cylon.Api/WorkActors/WorkActorEndpointRegistration.cs
    title: Retired provisioning routes and legacy actor inspection
  - id: initializer
    resource: ../../src/Cylon.Cli/RepositoryInitializer.cs
    title: Repository initialization
  - id: execution-handler
    resource: ../../src/Cylon.Application/WorkExecutions/StartWorkExecutionHandler.cs
    title: Caller execution start handler
  - id: review-handler
    resource: ../../src/Cylon.Application/WorkReviews/RecordSuccessfulWorkReviewHandler.cs
    title: Caller review handler
  - id: execution-operations
    resource: ../../src/Cylon.Domain/WorkExecutions/WorkExecutionOperations.cs
    title: Execution domain operations
  - id: review-operations
    resource: ../../src/Cylon.Domain/WorkReviews/WorkReviewOperations.cs
    title: Review domain operations
---

# WorkActor

`WorkActor` retains a historical human or agent record.
`WorkActorKind` has `Human` and `Agent` values.
The actor has a generated `WorkActorId`, a display name, an active state, and a version.

`WorkActor.New(...)` validates an ID and a complete state.
Use it to rehydrate an actor.
Use `WorkActorMutations.CreateHuman` or `CreateAgent` to create an actor with an event.
The factories accept an optional explicit actor ID.
They generate an ID through `GuidFactory` when the caller omits it.
`CreateWorkActorCommand` passes its optional `Id` through the same validation and event mechanisms.

| Property      | Type                 | Rule |
|---------------|----------------------|------|
| `Id`          | `WorkActorId`        | Must not be empty. |
| `Kind`        | `WorkActorKind`      | Must be `Human` or `Agent`. |
| `DisplayName` | `string`             | Must not be empty or whitespace. |
| `ProfileId`   | `AgentProfileId?`    | Null for humans; a nonempty ID for agents. |
| `IsActive`    | `bool`               | Deactivation changes `true` to `false`; actors cannot reactivate. |
| `Version`     | `int`                | Must be zero or greater and cannot decrease. |

`WorkActor.Deactivate(context)` returns `Result<(WorkActor, Event[])>`.
It returns one `WorkActorDeactivated` event when it changes an active actor.
It returns no events and leaves state unchanged when the actor is already inactive.
An invalid legacy context returns a validation error without changing state.
Actor mutations require a nonempty legacy actor ID and non-default time.
A caller-only context throws `InvalidOperationException` when actor mutations access its missing legacy ID.[^actor-context]

# AgentProfile

`AgentProfile` stores immutable agent configuration.
Its `Name`, `Provider`, and `Model` values must not be empty or whitespace.
`AgentProfile.New(...)` validates and sets its `AgentProfileId`.
`AgentProfileMutations.Create(...)` returns the profile and a rich `AgentProfileCreated` event.

An agent actor references an `AgentProfileId`.
A human actor cannot reference an agent profile.
The domain checks the identifier shape but does not check profile storage or existence.
The profile is configuration only.
Agent execution starts receive provider and model from the caller and store both on the attempt.
The API does not resolve an agent profile for these values.

# Audit events

`WorkActorCreated`, `WorkActorDeactivated`, and `AgentProfileCreated` derive from `WorkDomainEvent`.
The base event records aggregate identity, actor identity, version, and `OccurredAtUtc`.
The event time equals the supplied `MutationContext.Now`.
Creation events contain actor or profile values needed for an audit snapshot.
Mutation methods return events; callers decide how to publish them.

Caller-attributed execution and review operations do not check an actor's `IsActive` value.
These caller operations do not require a registered actor.[^caller-operations]
Legacy execution start and review overloads still require active actors.[^legacy-operations]

# Identifiers

* `WorkActorId` wraps a `Guid`.
* `AgentProfileId` wraps a `Guid`.

# Default Human command

`EnsureDefaultHumanCommand` remains an internal legacy command.
New work, plan, and review operations do not require its Human record.
The handler uses the reserved Human ID `33333333-3333-4333-8333-333333333333`.
It creates an active Human named `Human` through `CreateWorkActorCommand` when that ID does not exist.
It reuses the existing active Human at that ID without another creation event.
It refuses an inactive or non-human actor at that ID.
The unit of work serializes the existence check and creation within the same SQLite transaction.
Other actor IDs remain unchanged.

Creation uses the reserved non-human bootstrap audit ID `00000000-0000-4000-8000-000000000001`.
This audit identity has no Human actor record and cannot represent human approval.
The CLI does not invoke the command during `cylon init` and does not report its actor ID.

# HTTP and read contracts

`POST /api/work-actors/humans`, `GET /api/work-actors/browser`, and `PUT /api/work-actors/browser`
return `410 actor_api_retired`.
These routes do not mutate actor data, audit history, or repository configuration.
Unsafe requests still require JSON and a matching Origin.
The API ignores `X-Cylon-Client` and does not resolve configured actor IDs.

`GET /api/work-actors/{id}` uses `GetWorkActorQuery(Guid Id)`.
`WorkActorReadModel` exposes `Id`, `Kind`, `DisplayName`, `ProfileId`, `IsActive`, and `Version`.
Unknown IDs return `404`.

[^caller-operations]: `StartWorkExecutionHandler.cs:11-49`; `RecordSuccessfulWorkReviewHandler.cs:12-53`.
[^legacy-operations]: `WorkExecutionOperations.cs:18-29`; `WorkReviewOperations.cs:209-234`.
[^actor-context]: `WorkActorMutations.cs:13-18,31-39`; `MutationContext.cs:32-36`.
