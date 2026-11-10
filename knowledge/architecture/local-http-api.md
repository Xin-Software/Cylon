---
type: Architecture Pattern
title: Local HTTP API
description: ASP.NET Core host, work item route registration, local request checks, and audit attribution.
tags: [architecture, api, http, security, local]
sources:
  - id: program
    resource: ../../src/Cylon.Api/Program.cs
    title: API startup
  - id: config
    resource: ../../src/Cylon.Api/LocalApiConfiguration.cs
    title: Loopback binding and local configuration
  - id: frontend-host
    resource: ../../src/Cylon.Api/Program.cs
    title: WebAssembly asset and route hosting
  - id: boundary
    resource: ../../src/Cylon.Api/LocalApiBoundaryMiddleware.cs
    title: Host, origin, content type, and error middleware
  - id: routes
    resource: ../../src/Cylon.Api/WorkItems/WorkItemEndpointRegistration.cs
    title: Explicit work item route registration
  - id: caller-attribution
    resource: ../../src/Cylon.Api/WorkItems/WorkItemEndpointSupport.cs
    title: Caller validation for ordinary work item writes
  - id: knowledge-routes
    resource: ../../src/Cylon.Api/Knowledge/KnowledgeEndpointRegistration.cs
    title: Explicit knowledge route registration
  - id: knowledge-docs
    resource: ../../docs/knowledge-api.md
    title: Knowledge API documentation
  - id: plan-routes
    resource: ../../src/Cylon.Api/Plans/PlanEndpointRegistration.cs
    title: Explicit plan route registration
  - id: work-actor-routes
    resource: ../../src/Cylon.Api/WorkActors/WorkActorEndpointRegistration.cs
    title: Work actor provisioning and reads
  - id: execution-routes
    resource: ../../src/Cylon.Api/WorkExecutions/WorkExecutionEndpointRegistration.cs
    title: Execution start, completion, and history endpoints
  - id: review-routes
    resource: ../../src/Cylon.Api/WorkReviews/WorkReviewEndpointRegistration.cs
    title: Review, recovery, and history endpoints
  - id: actor-selection-route
    resource: ../../src/Cylon.Api/WorkActors/BrowserWorkActorSelectionEndpoint.cs
    title: Browser actor selection
  - id: plan-store
    resource: ../../src/Cylon.Infrastructure/Persistence/SqlitePlanStore.cs
    title: SQLite plan snapshot store
  - id: docs
    resource: ../../docs/local-work-item-api.md
    title: Local API user documentation
  - id: plan-docs
    resource: ../../docs/local-plans-api.md
    title: Local plan API user documentation
---

# Host and routes

`Cylon.Api` registers command and query handlers from `Cylon.Application`.
It registers SQLite persistence and audit event handling.
The API maps the work item, knowledge, plan, and work actor features explicitly.
Work item intent routes have separate endpoint files.
Execution and review routes have feature registration files.
OpenAPI metadata describes each business operation's purpose, inputs, success response, and relevant ProblemDetails errors.
The document excludes the optional `/_cylon/health` and `/_cylon/shutdown` routes and the unmatched `/api/{**path}` fallback.
This exclusion changes documentation only; it does not change route availability or behavior.
The host maps Scalar at `/scalar` in Development and Production, including CLI launches.
Scalar loads the canonical document from `/openapi/v1.json`.
The host maps `/openapi` and `/openapi/v1.json` through `MapOpenApi` outside environment checks.
Both paths return status 200 with OpenAPI JSON directly.
The `/openapi` mapping uses the framework's default `v1` document without a redirect or separate generator.
The host serves the Blazor WebAssembly application from the same origin.
An API-prefix fallback returns a normalized JSON 404 instead of the frontend shell.
Known API paths with unsupported methods retain normalized JSON 405 responses.
Static asset responses pass through without buffering, after the loopback host check.

Knowledge route behavior and local inference limits are described in [Knowledge API](../../docs/knowledge-api.md).

Endpoints import messages, supporting DTOs, and enums from `Cylon.Application.Contracts.WorkItems`.
Their definitions are in `src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs`.
Endpoint processing sends GUID identities rather than constructing domain identities.
Mutation commands return named `WorkItemIdResponse` or `WorkItemIdsResponse` contract records.
API response wrappers remain in `src/Cylon.Api/WorkItems/WorkItemApiResponses.cs` to preserve HTTP and OpenAPI shapes.
Startup discovers handlers from their Application assembly, not from the Contracts message assembly.

Kestrel listens on IPv4 and IPv6 loopback addresses.
The host rejects configured URLs that do not use HTTP loopback hosts.
It rejects direct Kestrel endpoint overrides.
The request boundary accepts only `localhost` and literal loopback IP host names.
It rejects non-loopback DNS names to prevent DNS rebinding through the `Host` header.

# Mutation boundary

The boundary does not require or interpret `X-Cylon-Client`.
It does not infer a caller kind from a header or transport property.
Every unsafe `/api` request requires exactly one `Origin` header matching the request scheme, host, and effective port.
A missing `Origin` returns `400 same_origin_required`.
A duplicate, malformed, or nonmatching `Origin` returns `400 cross_origin_request`.
These Origin checks apply without regard to `X-Cylon-Client`.
Mutation requests still require a JSON content type.
Control routes remain outside the unsafe `/api` Origin check and retain their control-token validation.
The host check still rejects non-loopback request hosts before route handling.

Ordinary work item writes require a root `attribution` object with a `human` or `agent` kind.
They reject obsolete actor fields before claim validation and do not read `X-Cylon-Client`.
`WorkItemEndpointSupport` creates caller contexts with server time and no actor ID.[^caller-attribution]
The claim records audit attribution only; it does not authenticate the caller.

Execution, review, plan, knowledge, and actor provisioning writes retain their current handlers.
Those writes remain outside this partial migration.
Some legacy audited handlers still describe `X-Cylon-Client` values `browser` and `agent`.
Query-only POST routes do not need this label.
The label does not authenticate the caller.

Legacy handlers obtain actor IDs from configuration and timestamps from `TimeProvider`.
They create `Cylon.Application.Contracts.MutationContext` with the selected ID and time.
Application converts that context into its domain counterpart.
The default IDs are stable and nonempty.
`cylon init` creates the reserved default Human through the application command pipeline.
API startup does not create actors or select that Human.
The default browser context ID remains reserved for non-human audit attribution.
It is not a provisioned actor and does not authenticate callers.

The API exposes human actor provisioning and actor reads under `/api/work-actors`.
`GET /api/work-actors/browser` reports the persisted selection, effective actor, and restart requirement.
`PUT /api/work-actors/browser` accepts only an existing, active Human actor ID.
The endpoint writes `.cylon/config.json` atomically and preserves unrelated properties.
The API applies the persisted browser selection only after a cold restart.
An explicit `Cylon:Api:BrowserActorId` configuration value overrides the repository selection.
The CLI passes the main checkout's config path, so linked worktrees share the selection.

Existing-item mutation routes require one quoted positive integer `If-Match` value.
The API maps missing, malformed, and stale preconditions to 428, 400, and 412.
The command handler checks the version inside the transaction.

Execution routes expose start, completion, and ordered attempt history under `/api/work-items/{id}/executions`.
Review routes expose success, failure, and atomic decomposition under each execution's `/review` route.
An Unresolved failure review moves a failed or abandoned attempt's item to Blocked.
It requires the failure cause, recommendation, and recovery reason.
There is no direct block endpoint or application command.
The unblock endpoint returns those items to Ready after resolution.
`GET /api/work-items/{id}/reviews` returns immutable criterion and recovery snapshots.
All lifecycle mutations require the current item's quoted ETag.
The application preserves actor, dependency, hierarchy, and pending-review domain checks.
Item, execution, review, recovery children, and audit changes share the existing SQLite transaction.
The API adds no provider or autonomous worker.

Plan routes use `/api/plans`.
They support creation, detail reads, filtered paged reads, title and body changes, checklist changes, agreement, withdrawal, closure, and abandonment.
Plan mutation bodies include the expected content `revision`.
The API supplies `If-Match` aggregate versions and server-created mutation context.
Agreement and withdrawal load the configured actor from persistence.
Missing, inactive, and non-Human configured actors return actionable errors.
Plan snapshots and audit events commit in the same SQLite transaction.

# Error responses

The API returns ProblemDetails with stable `code` and `traceId` fields.
It maps typed validation, business-rule, missing-item, and concurrency errors.
Unexpected exceptions return a generic 500 response without internal messages.
Middleware normalizes binding errors and unmatched routes to the same ProblemDetails shape.

[^caller-attribution]: WorkItemEndpointSupport.cs
