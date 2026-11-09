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
---

# WorkActor

`WorkActor` represents a human or agent that can be assigned work.
`WorkActorKind` has `Human` and `Agent` values.
The actor has a generated `WorkActorId`, a display name, an active state, and a version.

`WorkActor.New(...)` validates an ID and a complete state.
Use it to rehydrate an actor.
Use `WorkActorMutations.CreateHuman` or `CreateAgent` to create an actor with an event.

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
