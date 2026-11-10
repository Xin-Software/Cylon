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
    title: Default Human initialization handler
  - id: read-handler
    resource: ../../src/Cylon.Application/WorkActors/GetWorkActorHandler.cs
    title: Actor read handler
  - id: endpoints
    resource: ../../src/Cylon.Api/WorkActors/WorkActorEndpointRegistration.cs
    title: Human provisioning and actor inspection
  - id: initializer
    resource: ../../src/Cylon.Cli/RepositoryInitializer.cs
    title: Repository initialization
---

# WorkActor

`WorkActor` represents a human or agent that can be assigned work.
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
An invalid context returns a validation error without changing state.
Every mutation requires a nonempty context actor ID and non-default time.

# AgentProfile

`AgentProfile` stores immutable agent configuration.
Its `Name`, `Provider`, and `Model` values must not be empty or whitespace.
`AgentProfile.New(...)` validates and sets its `AgentProfileId`.
`AgentProfileMutations.Create(...)` returns the profile and a rich `AgentProfileCreated` event.

An agent actor references an `AgentProfileId`.
A human actor cannot reference an agent profile.
The domain checks the identifier shape but does not check profile storage or existence.
The profile is configuration only.
Future execution records must snapshot the provider and model that the execution used.

# Audit events

`WorkActorCreated`, `WorkActorDeactivated`, and `AgentProfileCreated` derive from `WorkDomainEvent`.
The base event records aggregate identity, actor identity, version, and `OccurredAtUtc`.
The event time equals the supplied `MutationContext.Now`.
Creation events contain actor or profile values needed for an audit snapshot.
Mutation methods return events; callers decide how to publish them.

The actor's `IsActive` value supports later execution and review validation.
This domain does not add execution or review operations.

# Identifiers

* `WorkActorId` wraps a `Guid`.
* `AgentProfileId` wraps a `Guid`.

# Default Human provisioning

Explicit repository initialization sends `EnsureDefaultHumanCommand` through the application command pipeline.
The handler uses the reserved Human ID `33333333-3333-4333-8333-333333333333`.
It creates an active Human named `Human` through `CreateWorkActorCommand` when that ID does not exist.
It reuses the existing active Human at that ID without another creation event.
It refuses an inactive or non-human actor at that ID.
The unit of work serializes the existence check and creation within the same SQLite transaction.
Other actor IDs remain unchanged.

Creation uses the reserved non-human bootstrap audit ID `00000000-0000-4000-8000-000000000001`.
This audit identity has no Human actor record and cannot represent human approval.
Initialization prints the default Human ID and selects it for browser requests in `.cylon/config.json`.
Repeated initialization preserves an existing browser actor selection.
The CLI startup path must call initialization with `provisionDefaultHuman: false`.

# HTTP and read contracts

`POST /api/work-actors/humans` accepts a nonblank `displayName` and returns an actor ID with status `201`.
The endpoint creates only Humans and never accepts a caller-selected ID or profile.
The command pipeline commits the actor and its audit event together.
The local API boundary still validates client headers, JSON content types, and browser origins.
HTTP provisioning uses the configured client identity for audit attribution.
Browser mutations without selection use fallback ID `11111111-1111-4111-8111-111111111111` for reserved non-human audit attribution.
The fallback does not represent Human selection or approval.
The POST has no idempotency guarantee; repeated requests create different actors.
An unknown outcome requires reconciliation, not an automatic retry.
See `docs/work-actors.md` for the operator recovery rules.

`GET /api/work-actors/{id}` uses `GetWorkActorQuery(Guid Id)`.
`WorkActorReadModel` exposes `Id`, `Kind`, `DisplayName`, `ProfileId`, `IsActive`, and `Version`.
Unknown IDs return `404`.
