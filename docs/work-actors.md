# Work actors

`WorkActor` represents a human or an agent that can work on items.
Its `Kind` property identifies the actor type.
The factory creates an active actor with a generated ID and an audit event.

## Public operations

| Operation | Return type | Purpose |
|-----------|-------------|---------|
| `WorkActor.New(id, kind, displayName, profileId, version, isActive)` | `Result<WorkActor>` | Validates stored state without events. |
| `WorkActorMutations.CreateHuman(displayName, context)` | `Result<(WorkActor, Event[])>` | Creates an active human. |
| `WorkActorMutations.CreateAgent(displayName, profileId, context)` | `Result<(WorkActor, Event[])>` | Creates an active agent. |
| `actor.Deactivate(context)` | `Result<(WorkActor, Event[])>` | Deactivates an actor. |
| `AgentProfile.New(id, name, provider, model)` | `Result<AgentProfile>` | Validates stored profile data without events. |
| `AgentProfileMutations.Create(name, provider, model, context)` | `Result<(AgentProfile, Event[])>` | Creates a profile and an audit event. |

## Human and agent profiles

A human actor has no agent profile.
An agent actor must reference a nonempty `AgentProfileId`.
The domain rejects profile references on human actors.

`AgentProfile` stores immutable configuration for an agent.
Its name, provider, and model must contain non-whitespace text.
`AgentProfileMutations.Create` returns the profile and an `AgentProfileCreated` audit event.
The profile describes configuration only.
An execution must store the provider and model that it actually used.

## Actor lifecycle

An actor starts active.
`WorkActor.Deactivate` changes an active actor to inactive and returns a deactivation event.
A second deactivation is a no-op and returns no event.
An inactive actor cannot become active again.
Invalid mutation context returns a validation error without changing actor state.
Every operation checks context before it handles a no-op.
Context requires a nonempty actor ID and a non-default time.
Deactivation increases the version once per loaded instance.
Version overflow returns a validation error without changing actor state.

The `IsActive` property gives later execution and review rules the actor's current state.
This document does not define those operations.

## Audit events

Actor and profile audit events inherit their timestamp from `WorkDomainEvent`.
Each event uses the time from the supplied mutation context.
Creation events include the actor or profile values needed for an audit record.
Mutation methods return events to the caller.
The caller decides how to publish them.
