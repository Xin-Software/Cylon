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
  - id: work-item-changes
    resource: ../../src/Cylon.Api/WorkItems/WorkItemChangesEndpoint.cs
    title: Work-item change event stream
  - id: work-item-changes-broadcaster
    resource: ../../src/Cylon.Api/WorkItems/WorkItemChangesBroadcaster.cs
    title: In-process work-item change broadcaster
  - id: work-item-changes-handler
    resource: ../../src/Cylon.Api/WorkItems/WorkItemChangesEventHandler.cs
    title: Post-commit work-item change notifications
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
    title: Retired provisioning routes and legacy actor reads
  - id: execution-routes
    resource: ../../src/Cylon.Api/WorkExecutions/WorkExecutionEndpointRegistration.cs
    title: Execution start, completion, and history endpoints
  - id: review-routes
    resource: ../../src/Cylon.Api/WorkReviews/WorkReviewEndpointRegistration.cs
    title: Review, recovery, and history endpoints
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
`GET /api/work-items/changes` also passes through without buffering after the loopback host check.
Other API responses retain response buffering and normalization.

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

Execution, review, plan, and knowledge audited writes require root caller attribution.
They use server time and do not load configured actors or profiles.
Execution start, completion, and review claims remain separate action records.
Query-only POST routes do not need attribution.
`cylon init` creates or validates the repository database without creating or selecting actors.
API startup does not create or select actors.
Business API writes do not require configured actors or profiles.

Actor provisioning and browser-selection routes return `410 actor_api_retired`.
They do not change actor data, audit history, or repository configuration.
`GET /api/work-actors/{id}` remains available for legacy actor inspection.
The API ignores actor ID settings and historical repository selections.
The CLI preserves legacy configuration files without reading or passing them to the API.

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
The application preserves dependency, hierarchy, and pending-review domain checks.
Item, execution, review, recovery children, and audit changes share the existing SQLite transaction.
Each review write uses the shared audited-request parser.
It rejects missing or invalid caller attribution and obsolete actor identity fields.
The API adds no provider or autonomous worker.
The change stream reports work-item IDs and versions through `text/event-stream`.
The server sends `work-item-change` events with `{ id, version }` payloads.
The server sends a `heartbeat` event immediately and every 15 seconds.
The event handler queues notifications with `IAfterCommitActions`, so rolled-back writes publish nothing.
Each subscriber has a bounded 64-item notification channel and a bounded one-item overflow signal channel.
When a notification cannot enter the full channel, the stream sends `work-item-reset` with null ID and version fields.
Clients refresh authoritative work-item data after a reset.
The stream does not require the optional API control token.

Plan routes use `/api/plans`.
They support creation, detail reads, filtered paged reads, title and body changes, checklist changes, agreement, withdrawal, closure, and abandonment.
Plan mutation bodies include the expected content `revision`.
The API supplies `If-Match` aggregate versions and server-created caller context.
Agreement and withdrawal use caller attribution without actor lookup or role authorization.
Plan snapshots and audit events commit in the same SQLite transaction.

# Error responses

The API returns ProblemDetails with stable `code` and `traceId` fields.
It maps typed validation, business-rule, missing-item, and concurrency errors.
Unexpected exceptions return a generic 500 response without internal messages.
Middleware normalizes binding errors and unmatched routes to the same ProblemDetails shape.

[^caller-attribution]: WorkItemEndpointSupport.cs
