# Local work item HTTP API

The API exposes work items over loopback HTTP. It stores work items and audit events in SQLite.
Work-item routes do not provide caller authentication, retries, or idempotency keys.

For the intended repository-local workflow, see [Repository-local use and CLI](repository-local-use.md).
The CLI starts, discovers, reports, and stops the repository's shared API.
For plan routes and their content-revision rules, see [Local plan HTTP API](local-plans-api.md).
Optional API control routes are implemented when a control token is configured.

## Run the API

Run the API from the repository root:

```sh
dotnet run --project src/Cylon.Api/Cylon.Api.csproj
```

The default launch profile listens on `http://localhost:5280`.
The server binds the IPv4 and IPv6 loopback addresses.
The host accepts only `localhost` and literal loopback IP addresses.
It rejects wildcard, non-loopback, and DNS host names.

The server reads `ASPNETCORE_URLS` and other URL overrides.
Every configured URL must use HTTP and a loopback host.
For example, `ASPNETCORE_URLS=http://localhost:5281` selects port 5281.
`ASPNETCORE_URLS=http://127.0.0.1:0` requests an OS-assigned IPv4 loopback port.
The default port and configured fixed-port behavior remain unchanged.
The server rejects direct Kestrel endpoint overrides.
The server does not redirect local HTTP to HTTPS.

## API reference

Open `/scalar` to view the Scalar API reference.
Scalar loads the canonical OpenAPI document from `/openapi/v1.json`.
Both `/openapi` and `/openapi/v1.json` return the OpenAPI JSON directly with status 200.
These routes remain available in Development and Production, including when the CLI starts the API.
Use the running API address for each path.
The existing loopback checks and mutation requirements still apply.
The OpenAPI document describes work-item, plan, knowledge, and legacy actor operations.
It excludes optional `/_cylon/health` and `/_cylon/shutdown` routes and the unmatched `/api/{**path}` fallback.
These routes retain their runtime behavior.

## Project selection

On the central host, send one stable project ID in `X-Cylon-Project` on every work item and plan request.
Use the same header for work item change streams, model routing settings, and legacy actor routes.
Read registered project IDs from `GET /api/projects`.
Project records remain available when linked Git checkouts are unavailable.

## Model routing settings

Use `GET /api/settings/model-routing` to read the four model routes and the current `ETag`.
Use `PUT /api/settings/model-routing` to replace the settings.
Send the current `ETag` in `If-Match`, the matching `Origin`, and a JSON body with caller attribution.

The route fields are `low`, `medium`, `high`, and `veryHigh`.
Each field accepts a model identifier or alias.
Set a model to null or blank to clear its route.
Send `strictModelEnforcement` as a Boolean.
It defaults to false.
A stale `If-Match` returns 412 and leaves settings unchanged.

Cylon stores settings revisions in a SQLite file beside the shared work database.
Each changed revision preserves the settings, caller claim, and write time together.
These revisions form a separate settings history.

## Resolve the model route at handoff

Use `GET /api/work-items/{id}/handoff` immediately before each work item delegation.
Use the child's ID when you delegate a child.
The response uses the item's saved difficulty and the current model routing settings.

The item must be Ready or Rejected.
It must have a saved difficulty and no pending execution or review.
All its dependencies must be Done.
The API returns 409 if the item fails these checks.

A response with a configured `model` includes the workspace's `strictModelEnforcement` setting.
A null `model` selects the harness default and sets `strictModelEnforcement` to false.
Use the harness default without a model override or a model-selection prompt.
This read creates no execution.

### Record a routing blocker

Use `POST /api/work-items/{id}/block-routing` when a model route prevents work from starting.
Send `requestedModel`, `harness`, `reason`, and caller attribution.
Use the handoff response's `routingVersion` and item ETag.
Cylon returns 412 when the item or settings version changes.
The operation accepts Ready or Rejected items with no current execution.
Cylon records the blocker in audit history and preserves the attempt count.
After the user resolves the reason, use the existing unblock operation.

## Optional lifecycle control

Set a non-empty `Cylon__Api__ControlToken` value to expose the lifecycle routes.
Without this setting, the API does not expose these routes.
Both routes require one matching `X-Cylon-Control-Token` header.
Missing or incorrect tokens return 401.

```sh
Cylon__Api__ControlToken=YOUR_RANDOM_TOKEN dotnet run --project src/Cylon.Api/Cylon.Api.csproj
curl -i http://localhost:5280/_cylon/health \
  -H 'X-Cylon-Control-Token: YOUR_RANDOM_TOKEN'
```

`POST /_cylon/shutdown` returns 202 and requests graceful host shutdown after the response completes.
The control route requires its token and a JSON content type.
It does not require `Origin` or `X-Cylon-Client`:

```sh
curl -i -X POST http://localhost:5280/_cylon/shutdown \
  -H 'X-Cylon-Control-Token: YOUR_RANDOM_TOKEN' \
  -H 'Content-Type: application/json' \
  -d '{}'
```

The control token manages lifecycle only.
It does not authenticate work-item API callers.

The direct-launch default for shared work records is `Data/work-items.sqlite`, relative to the process working directory.
Set `Cylon__Api__DatabasePath` to use another file.
The server creates the containing directory when required.
Knowledge selects a branch-bound database through the workspace header.
The CLI uses the main checkout’s `.cylon/work-items.sqlite` for its shared database and migration commands.
See the [repository guide](repository-local-use.md#migrate-an-existing-corpus) for migration and recovery.

## Audit attribution

Every unsafe `/api` request requires exactly one matching `Origin` header.
The Origin must match the request scheme, host, and effective port.
Missing Origin returns `400 same_origin_required`.
Duplicate, malformed, or nonmatching Origin returns `400 cross_origin_request`.
Work-item creation and ordinary work-item mutations require a root `attribution` object.
The object requires `kind` set to lowercase `human` or `agent`.
It accepts an optional nonblank `label`.
These unverified claims grant no permissions.
Human and agent callers have the same application permissions.
Neither caller kind requires actor registration or selection.
The server stores the claim with audit events without actor lookup.
The server assigns timestamps and does not infer a kind from headers or transport.
These routes ignore `X-Cylon-Client`.
They reject `actorId`, `executorId`, `reviewerId`, and `agreedBy` with `400 legacy_attribution_not_supported`.
Missing or invalid attribution returns `400 invalid_attribution`.
Execution start and completion also require root caller attribution.
They ignore `X-Cylon-Client` and do not load configured actors or profiles.
Agent execution starts require explicit nonblank provider and model values.
Human starts may omit both values or send them as null.
Completion records a separate caller claim and accepts any caller for the current attempt.
Execution history preserves caller claims and nullable legacy executor fields.
Success, failure, and decomposition reviews also require root caller attribution.
They use the shared audited-request parser and do not look up reviewers or actors.
Review attribution stays separate from execution start and completion attribution.
New reviews return null legacy reviewer and self-review fields.
Review history preserves historical reviewer IDs and self-review claims.
Query-only POST requests do not require caller attribution.
They do not create audit events.
The API ignores `X-Cylon-Client` and does not resolve configured actor IDs.

Actor provisioning and browser-selection routes return `410 actor_api_retired`.
They do not mutate actor data or repository configuration.
`GET /api/work-actors/{id}` remains available for legacy actor reads.

All unsafe API requests require the matching Origin, regardless of caller claim.
Mutations also require a JSON content type.
These requirements block ordinary cross-site form submissions.
They do not replace authentication or protect against code already running on the local machine.

## Application callers

Application commands use caller mutation contexts.
Audited work-item API writes include root caller attribution.
.NET callers import `Cylon.Application.Contracts.WorkItems` for messages, enums, supporting DTOs, and read models.
The definitions are in `src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs`.
Callers use `Cylon.Application.Contracts.MutationContext` from `src/Cylon.Application.Contracts/MutationContext.cs`.
Commands accept GUIDs instead of domain identity wrappers.
They return `WorkItemIdResponse` or `WorkItemIdsResponse` instead of domain IDs.
`GetWorkItemQuery` accepts a GUID and returns the contract `WorkItemReadModel`.
`ListWorkItemsQuery` returns `PagedResponse<WorkItemReadModel>` with contract enum filters and an optional GUID parent ID.

Handlers remain in `Cylon.Application.WorkItems`.
Application performs domain conversions and preserves domain validation.
The API keeps its response wrappers and uses contract enums.
History responses add separate attribution fields and make legacy identity fields nullable.

## Routes

All routes use `/api/work-items`.
The JSON contract uses camel-case property names, GUID strings, and string-only enum values.

| Method and route | Purpose | Success |
|---|---|---|
| `POST /api/work-items` | Create an item. | 201, `{ "id": "..." }`, and a `Location` header. |
| `GET /api/work-items/changes` | Stream committed work-item changes. | 200 with `text/event-stream`. |
| `GET /api/work-items/{id}` | Read one item. | 200 with the item and a quoted version `ETag`. |
| `GET /api/work-items` | Read a page of items. | 200 with `page`, `pageSize`, `totalCount`, `unfilteredTotalCount`, `totalPages`, and `items`. |
| `POST /api/work-items/{id}/ready` | Mark an item ready. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/unblock` | Return a blocked item to ready. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/cancel` | Safely cancel an item. | 200, `{ "id": "..." }`. |
| `PUT /api/work-items/{id}/dependencies` | Replace dependencies. | 200, `{ "id": "..." }`. |
| `PUT /api/work-items/{id}/verification-criteria` | Replace verification criteria. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/decomposition` | Create child items. | 200, `{ "ids": ["..."] }`. |
| `POST /api/work-items/{id}/executions` | Start an attempt. | 200, `{ "id": "..." }`. |
| `PUT /api/work-items/{id}/executions/{executionId}/model` | Record the actual model for the current routed attempt. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/executions/{executionId}/complete` | Record an attempt outcome. | 200, `{ "id": "..." }`. |
| `GET /api/work-items/{id}/executions` | Read execution history. | 200 with an `items` array. |
| `POST /api/work-items/{id}/executions/{executionId}/review/success` | Record criterion results. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/executions/{executionId}/review/failure` | Choose retry, unresolved, or cancel recovery. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/executions/{executionId}/review/decompose` | Review failure and create recovery children atomically. | 200, `{ "id": "..." }`. |
| `GET /api/work-items/{id}/reviews` | Read immutable review history. | 200 with an `items` array. |

## Work-item change stream

The change stream sends an initial heartbeat and sends more heartbeats every 15 seconds.
Committed changes use the `work-item-change` event name and include an item ID and version:

```text
event: work-item-change
data: {"id":"...","version":2}
```

Heartbeat events use the `heartbeat` event name and keep the connection open.
The stream publishes changes only after the database transaction commits.
Each subscriber buffers at most 64 work-item changes.
If a new notification cannot enter the full buffer, the stream sends a `work-item-reset` event with null ID and version fields:

```text
event: work-item-reset
data: {"id":null,"version":null}
```

The reset event means that the client may have missed changes.
Clients must refresh authoritative data after receiving this event.
The API coalesces pending reset signals and keeps their buffer bounded.
The endpoint retains the loopback host check and does not require a control token.
The stream has no history or replay, so clients should refresh current data after reconnecting.

List queries accept `page`, `pageSize`, `status`, `kind`, and `parentId`.
`page` defaults to 1.
`pageSize` defaults to 25 and cannot exceed 100.
Invalid values return 400 instead of being clamped.
The list order uses creation time descending, then ID descending.
Filters use enum names such as `status=backlog` and `kind=general`.

The create request uses `title`, `description`, `kind`, and root `attribution`.
It accepts an optional nullable GUID `planId`.
Omitting `planId` or sending `null` creates an unlinked item.
A supplied nonempty GUID remains in storage, item reads, and the creation audit.
The API does not check plan existence or status.
An empty or malformed GUID returns 400 without creating an item or audit entry.
The plan identity is immutable after creation.

The create request accepts `difficulty` with values `low`, `medium`, `high`, or `veryHigh`.
Agent callers must supply a rating.
Human callers can omit it or send `null`.
The API rejects invalid ratings without creating an item or audit entry.
List and detail responses return the saved rating.
They return `null` for unrated items, including those created before this field existed.

Set the first rating on an existing item with `PUT /api/work-items/{id}/difficulty`.
Send the rating in `difficulty` and include root `attribution`.
Supply the current item version in `If-Match`.
The API returns 412 for a stale version.
If the request uses the current version, an already rated item returns 409.
A Done or Cancelled item returns 400.

Every ordinary work-item write request requires root `attribution`.
The cancel request uses a nonblank `reason`.
The dependencies request uses `dependencies`, an array of GUIDs.
The criteria request uses `verificationCriteria`, an array of objects with `id`, `description`, `verificationMethod`, and optional `verificationHint`.
The decomposition request uses a `children` array.
Each child has a temporary `referenceId`, a `parentId`, a title, description, kind, dependencies, and verification criteria.
The server replaces each temporary child reference with a new item ID.
Child parent and dependency references can point to the parent item or another child reference.
The root attribution applies to every event in an atomic decomposition.
Agents must supply a valid `difficulty` for each child in ordinary or recovery decomposition.
Human callers can omit child difficulty or send `null`.
A missing required rating or invalid rating rejects the whole request.
Decomposition preserves the parent rating and stores each child rating independently.

Ready and unblock requests use a root `attribution` object.

## Execution and review

Start an attempt only when the item is `Ready` or `Rejected`.
Every declared dependency must be `Done`.
Include a root `attribution` object in every start and completion request.
Use lowercase `human` or `agent` for `attribution.kind`.
The optional `label` must contain non-whitespace text.
An agent start must include the actual provider and model for that attempt.
Use `unknown` for values the harness cannot confirm.
For routed attempts, send the configured identifier or alias as `requestedModel`.
Start attribution, provider, and requested model remain fixed for the attempt.
A human start may omit the metadata fields or send null.
The API records an attempt; it does not run an execution provider or worker.

To record a known model during a routed attempt, send `actualModel` and root caller attribution to the model route.
Supply the current work item version in `If-Match`.
The model route advances execution history without changing the work item version.
Use the harness evidence for the actual model.
Keep the model `unknown` until that evidence is available.
Repeating the same evidence leaves the execution unchanged.
The server rejects any attempt to replace a known actual model.

Complete an attempt with `outcome` set to `succeeded`, `failed`, or `abandoned`.
Include a nonblank `summary`.
For a routed attempt, include `actualModel` if actual model evidence is available at completion.
Completion freezes the execution record.
Use completion attribution that describes this caller, not the starting caller.
The caller can differ from the start claim.
The current execution ID, item ID, and attempt number must match.
Ordinary completion moves the item to `AwaitingReview`.
If harness evidence confirms a model mismatch during a routed attempt, include `modelMismatch: true` at completion.
Cylon retains the completed attempt and moves the work item to `Blocked`.
Use `POST /api/work-items/{id}/executions/{executionId}/model-mismatch/recover` to resolve this blocker.
Send the current item ETag, human caller attribution, and `decision`.
Use `review` to return the same attempt to `AwaitingReview`.
Use `retry` to return the item to `Ready` for a fresh attempt.
Do not retry an attempt after an uncertain response.
Read the item and execution history before deciding whether to repeat an operation.

Successful review uses `criterionResults`, with one `{ "criterionId": "...", "passed": true }` entry per current criterion.
The review stores immutable copies of criterion text, method, and hints.
All passing results move the item to `Done` only when every child branch is closed.
Any failed result moves the item to `Rejected`.
An open child prevents approval and preserves the pending review.

Failure review requires `recoveryDecision`, `cause`, and `recommendation`.
`retry` returns the item to `Ready`.
`unresolved` blocks the item after a failed or abandoned execution and requires `recoveryReason`.
The execution discovers the blocker; its failure review records the blocking decision.
Use the failure review to record this execution blocker.
Use `POST /api/work-items/{id}/unblock` after resolving the blocker to return the item to `Ready`.
`cancel` cancels the item and requires `recoveryReason`.
`decompose` uses the separate `review/decompose` endpoint.
That endpoint requires a clear resolution, a recovery reason, and complete child specifications.
It creates the review, recovery children, prerequisite links, and audit events in one transaction.
Every recovery child must become `Done` before the parent can start again.
Cancelled prerequisites do not satisfy this rule.

Each review route requires a root `attribution` object.
Use lowercase `human` or `agent` for `attribution.kind`.
The optional `label` must contain non-whitespace text.
The claim describes the review caller without verifying identity.
It does not authenticate a reviewer or compare the review claim with earlier claims.
The review history exposes `reviewAttribution` separately from execution start and completion claims.
New reviews return null for legacy `reviewerId` and `isSelfReview`.
Historical reviews preserve their stored reviewer ID and self-review value.

History responses contain an `items` array.
Execution entries include nullable legacy executor fields, attempt metadata, outcome, and summary.
Read the configured request from `requestedModel` and the actual model from `model`.
Each execution entry includes separate `startAttribution` and nullable `completionAttribution` objects.
Old completed executions without a reliable completion claim expose `unknown` legacy attribution.
Review entries preserve nullable legacy executor and reviewer IDs plus historical `isSelfReview`.
They expose separate `reviewAttribution` with `kind`, `label`, and `source`.
New reviews use `source: "caller"` and null legacy reviewer and self-review values.
Legacy reviews retain stored IDs and self-review claims with `source: "legacy"`.
An unknown item returns 404.

An agent start request uses this JSON body:

```json
{
  "provider": "example-provider",
  "model": "example-model",
  "attribution": {
    "kind": "agent",
    "label": "build worker"
  }
}
```

Human starts may omit provider and model:

```json
{
  "attribution": {
    "kind": "human",
    "label": "operator"
  }
}
```

Completion supplies its own caller claim:

```json
{
  "outcome": "succeeded",
  "summary": "The attempt passed.",
  "attribution": {
    "kind": "human",
    "label": "operator"
  }
}
```

Successful review request:

```json
{
  "criterionResults": [
    { "criterionId": "11111111-1111-4111-8111-111111111111", "passed": true }
  ],
  "attribution": {
    "kind": "agent",
    "label": "quality reviewer"
  }
}
```

Replace the example criterion ID with the current item's criterion ID.
Send an empty array when the item has no criteria.

Failure review request:

```json
{
  "recoveryDecision": "unresolved",
  "cause": "The required service is unavailable",
  "recommendation": "Restore the service before another attempt",
  "recoveryReason": "External input is missing",
  "attribution": {
    "kind": "human",
    "label": "recovery reviewer"
  }
}
```

Recovery decomposition request:

```json
{
  "cause": "The test found a defect",
  "recommendation": "Correct the defect before retrying",
  "recoveryReason": "The correction has a clear scope",
  "resolutionIsClear": true,
  "attribution": {
    "kind": "agent",
    "label": "recovery reviewer"
  },
  "children": [
    {
      "id": "22222222-2222-4222-8222-222222222222",
      "parentId": "33333333-3333-4333-8333-333333333333",
      "title": "Correct the defect",
      "description": "Implement the identified correction",
      "kind": "implementation",
      "difficulty": "medium",
      "dependencies": [],
      "verificationCriteria": []
    }
  ]
}
```

Replace `parentId` with the reviewed item ID.
Recovery children must be direct children of that item.
Each `id` is a unique client reference, not a persisted child ID.
The application assigns persisted IDs and remaps child references.
Read `recoveryChildIds` from the saved review to identify the resulting children.
The recovery endpoint uses `id`, unlike normal decomposition's `referenceId`.
All three review routes reject missing or invalid attribution with `400 invalid_attribution`.
They reject `actorId`, `executorId`, `reviewerId`, or `agreedBy` with `400 legacy_attribution_not_supported`.

The Work Items panel exposes these lifecycle actions and history.
See [Work item lifecycle](work-item-lifecycle.md#work-items-ui) for controls and reconciliation rules.

Example create request:

```sh
curl -i http://localhost:5280/api/work-items \
  -H 'Content-Type: application/json' \
  -H 'Origin: http://localhost:5280' \
  -d '{"title":"Review API","description":"Review the local API","kind":"general","attribution":{"kind":"agent","label":"copilot"}}'
```

Example conditional mutation:

```sh
curl -i -X POST http://localhost:5280/api/work-items/ITEM_ID/ready \
  -H 'Content-Type: application/json' \
  -H 'Origin: http://localhost:5280' \
  -H 'If-Match: "1"' \
  -d '{"attribution":{"kind":"human","label":"operator"}}'
```

## Preconditions and errors

Every mutation to an existing item requires one quoted positive 32-bit decimal value without leading zeros in `If-Match`.
Use the version from the detail response `ETag`.
The server does not perform a read after a successful mutation.
Therefore, a successful mutation returns an identifier without a new `ETag`.

| Condition | Status | Problem code |
|---|---:|---|
| Missing `If-Match` | 428 | `precondition_required` |
| Malformed, weak, wildcard, or multiple `If-Match` values | 400 | `invalid_precondition` |
| Stale item version | 412 | `stale_version` |
| Invalid input or domain validation | 400 | `invalid_request` |
| Missing or invalid caller attribution | 400 | `invalid_attribution` |
| Agent metadata is missing, or a human start supplies metadata | 400 | `invalid_execution_metadata` |
| Obsolete actor identity field in an audited write | 400 | `legacy_attribution_not_supported` |
| Business rule violation | 409 | `business_rule_violation` |
| Missing item or route | 404 | `not_found` |
| Unsupported request content type | 415 | `json_required` |
| Unexpected server error | 500 | `internal_error` |

Every error uses ProblemDetails with `code` and `traceId` fields.
Unexpected errors do not expose internal messages.
Execution start and completion do not return `configured_actor_missing`.
The production OpenAPI document is available at `/openapi/v1.json`.

The API does not make creation idempotent.
If a client loses a create response, it should inspect the list before repeating the request.
