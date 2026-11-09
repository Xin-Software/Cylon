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
  - id: knowledge-routes
    resource: ../../src/Cylon.Api/Knowledge/KnowledgeEndpointRegistration.cs
    title: Explicit knowledge route registration
  - id: knowledge-docs
    resource: ../../docs/knowledge-api.md
    title: Knowledge API documentation
  - id: plan-routes
    resource: ../../src/Cylon.Api/Plans/PlanEndpointRegistration.cs
    title: Explicit plan route registration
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
The API maps the work item, knowledge, and plan features explicitly.
Each route has a separate endpoint file.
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

Every mutation requires `X-Cylon-Client` with the exact value `browser` or `agent`.
Every mutation requires a JSON content type.
Browser mutations require a same-origin `Origin` header.
Any supplied cross-origin header is rejected.
The client label selects audit attribution and does not authenticate the caller.

The server obtains mutation timestamps from `TimeProvider`.
It chooses browser or agent actor IDs from configuration.
It creates `Cylon.Application.Contracts.MutationContext` with the selected GUID and timestamp.
Application converts that context into its domain counterpart.
The default IDs are stable and nonempty.
The server does not seed actor records for these IDs.

Existing-item mutation routes require one quoted positive integer `If-Match` value.
The API maps missing, malformed, and stale preconditions to 428, 400, and 412.
The command handler checks the version inside the transaction.

Plan routes use `/api/plans`.
They support creation, detail reads, filtered paged reads, title and body changes, checklist changes, agreement, withdrawal, closure, and abandonment.
Plan mutation bodies include the expected content `revision`.
The API supplies `If-Match` aggregate versions and server-created mutation context.
Agreement and withdrawal load the configured actor from persistence.
The API does not create or seed actor records.
Plan snapshots and audit events commit in the same SQLite transaction.

# Error responses

The API returns ProblemDetails with stable `code` and `traceId` fields.
It maps typed validation, business-rule, missing-item, and concurrency errors.
Unexpected exceptions return a generic 500 response without internal messages.
Middleware normalizes binding errors and unmatched routes to the same ProblemDetails shape.
