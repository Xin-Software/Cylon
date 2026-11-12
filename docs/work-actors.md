# Work actors

`WorkActor` preserves legacy human and agent records.
Current API callers do not need actor provisioning, profiles, or actor selection.
Audited writes require unverified `human` or `agent` attribution with an optional nonblank label.
These claims grant no permissions.
See the [caller attribution contract](caller-attribution-contract.md) for request and compatibility rules.

Its `Kind` property identifies the actor type.
The factory creates an active actor with an audit event.
It generates an ID unless the caller supplies an explicit ID.

## Public operations

| Operation | Return type | Purpose |
|-----------|-------------|---------|
| `WorkActor.New(id, kind, displayName, profileId, version, isActive)` | `Result<WorkActor>` | Validates stored state without events. |
| `WorkActorMutations.CreateHuman(displayName, context, id = null)` | `Result<(WorkActor, Event[])>` | Creates an active human. |
| `WorkActorMutations.CreateAgent(displayName, profileId, context, id = null)` | `Result<(WorkActor, Event[])>` | Creates an active agent. |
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

Legacy domain execution and review overloads still check `IsActive`.
Current API operations do not load actors or enforce actor activity or ownership.

## Audit events

Actor and profile audit events inherit their timestamp from `WorkDomainEvent`.
Each event uses the time from the supplied mutation context.
Creation events include the actor or profile values needed for an audit record.
Mutation methods return events to the caller.
The caller decides how to publish them.

## Repository initialization

Run `cylon init` to create or validate the repository database.
The command does not create, select, or report an actor.
Initialization uses the main checkout database, including initialization from linked worktrees.
Repeated or concurrent initialization preserves existing actors and their audit records.

The default Human ID is `33333333-3333-4333-8333-333333333333`.
This ID identifies a local work actor, not an authenticated person.
The application still supports explicit default-Human provisioning.
The CLI does not invoke that application command.
API startup does not create actors.
Caller-attributed API writes do not require this actor.
The bootstrap command remains an internal compatibility operation, not a local setup step.

Explicit default-Human creation uses the reserved bootstrap audit ID `00000000-0000-4000-8000-000000000001`.
This ID represents non-human initialization activity.
It has no Human actor record and never represents human approval.

## Retired API routes

`POST /api/work-actors/humans` returns `410 actor_api_retired`.
It does not create an actor or an audit event.

`GET /api/work-actors/browser` and `PUT /api/work-actors/browser` return the same retired response.
They do not read or write browser selection configuration.

Every unsafe API request still requires JSON and one matching `Origin`.
Invalid transport headers can therefore fail before the retired route returns 410.
The API ignores `X-Cylon-Client` and caller identity fields on these retired routes.

`GET /api/work-actors/{id}` remains available for legacy actor inspection.
The response contains `id`, `kind`, `displayName`, `profileId`, `isActive`, and `version`.
The endpoint returns `404` when the actor does not exist.
