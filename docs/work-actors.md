# Work actors

`WorkActor` represents a human or an agent that can work on items.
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

The `IsActive` property gives later execution and review rules the actor's current state.
This document does not define those operations.

## Audit events

Actor and profile audit events inherit their timestamp from `WorkDomainEvent`.
Each event uses the time from the supplied mutation context.
Creation events include the actor or profile values needed for an audit record.
Mutation methods return events to the caller.
The caller decides how to publish them.

## Repository initialization

Run `cylon init` to create the repository database and its default active Human actor.
The actor's display name is `Human`.
The command prints the actor ID.
Initialization uses the main checkout database, including initialization from linked worktrees.
Repeated or concurrent initialization reuses the same default actor.
Initialization preserves other actors and their audit records.
Initialization refuses to replace an inactive or non-human actor at the reserved default ID.

The default Human ID is `33333333-3333-4333-8333-333333333333`.
This ID identifies a local work actor, not an authenticated person.
The operator must explicitly select a browser actor.
Initialization does not select one.
API startup does not create actors.

Default creation uses the reserved bootstrap audit ID `00000000-0000-4000-8000-000000000001`.
This ID represents non-human initialization activity.
It has no Human actor record and never represents human approval.

## HTTP provisioning

Send `POST /api/work-actors/humans` with JSON:

```json
{"displayName":"Operator"}
```

The display name must contain a non-whitespace character.
The endpoint creates an active Human without an agent profile.
The endpoint returns `201 Created`, `{"id":"<guid>"}`, and a `Location` header.
The endpoint does not accept a caller-selected actor ID through its request contract.
Actor storage and its creation audit event commit in one transaction.
Invalid requests or audit failures do not leave partial actor records.

Every unsafe `/api` request requires exactly one `Origin` header matching the API scheme, host, and effective port.
Missing Origin returns `400 same_origin_required`.
Duplicate, malformed, or nonmatching Origin returns `400 cross_origin_request`.
The audited Human provisioning POST temporarily requires JSON and `X-Cylon-Client: browser` or `agent`.
The API rejects a missing or unsupported label instead of defaulting to agent.
The label selects a legacy audit actor and does not authenticate a person.
The browser selection PUT requires Origin and JSON but does not require `X-Cylon-Client`.
Browser mutations without selection use fallback ID `11111111-1111-4111-8111-111111111111` for reserved non-human audit attribution.
This fallback does not select the default Human or record human approval.
Provisioning does not approve any plan or select the new browser actor.
Provisioning does not provide generic actor management, deactivation, or agent creation.

Send `GET /api/work-actors/{id}` to inspect an actor.
The response contains `id`, `kind`, `displayName`, `profileId`, `isActive`, and `version`.
The endpoint returns `404` when the actor does not exist.

## Retries and unknown outcomes

The provisioning POST has no idempotency guarantee.
Names are not unique.
Repeating a successful request creates a different actor, even when the name matches.

Do not automatically retry after a timeout, connection loss, or incomplete response.
The transaction can commit before the client receives its response.
If you received an ID or `Location`, use GET to inspect that exact actor.
Verify that its kind, name, and active state match your intended request.
Do not identify an actor only by its display name.

If you did not receive an ID, stop and reconcile the repository audit evidence with the operator.
This API does not provide a name search or an automatic unknown-outcome recovery endpoint.
Only send another POST after the operator resolves the outcome or explicitly accepts possible duplicate creation.
