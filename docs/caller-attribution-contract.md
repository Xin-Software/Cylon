# Caller attribution wire contract

**Status:** Business writes use caller attribution across plans, work items, executions, reviews, and knowledge.
The API retires actor provisioning and browser selection.
Legacy actor reads remain available.

This document records the agreed HTTP contract and implementation boundary.
Check the running OpenAPI document for routes and schemas in the deployed build.
It covers F1, "Specify the attribution wire contract," under agreed plan revision 11.
It does not replace the implementation plan or add an approval step.

## Attribution request object

Every audited write uses one top-level `attribution` object in its JSON body.
The object does not identify or authenticate a person, agent, or permission.
Its unverified kind and label grant no permissions.
Caller attribution does not grant application permissions.
Model mismatch recovery accepts a human claim for the recovery decision.
Cylon records that claim without verifying the caller’s identity.
Neither caller kind requires registration or actor selection.

```json
{
  "attribution": {
    "kind": "agent",
    "label": "copilot"
  }
}
```

`kind` is required. Its only accepted write values are lowercase `human` and `agent`.
The server rejects missing, null, non-string, whitespace-only, or other `kind` values.
`label` is optional. When present, it must be a nonblank string.
The server stores `label` as supplied, without lookup, uniqueness checks, or identity validation.
Omit `label` when the caller has no useful description.
Do not send `actorId`, `executorId`, `reviewerId`, or `agreedBy` as attribution.
The server never derives attribution from a header, actor record, profile, or transport.

Keep each operation's existing fields at the same JSON level as `attribution`.
For an atomic operation with nested child specifications, apply the root attribution to every event.
Do not repeat attribution in child specifications.
The server still assigns record IDs and timestamps.

### Execution start fields

An agent execution requires nonblank `provider` and `model` strings.
The server stores both supplied values as immutable snapshots for that attempt.
An agent profile or configured actor does not supply these values.
A human execution may omit `provider` and `model`, or send them as `null`.
The server rejects non-null provider or model values for a human execution.

```json
{
  "provider": "example-provider",
  "model": "example-model",
  "attribution": {
    "kind": "agent",
    "label": "copilot"
  }
}
```

For example, create a work item with one audited write:
These HTTP examples assume an API address of `http://127.0.0.1:5280`.
Replace each example Origin with the exact address reported by `cylon status` or `cylon start`.
Replace example IDs, `If-Match` values, and `expectedRevision` with current detail values before each request.

```http
POST /api/work-items
Origin: http://127.0.0.1:5280
Content-Type: application/json

{
  "title": "Write the contract",
  "description": "Specify caller attribution.",
  "kind": "documentation",
  "attribution": {
    "kind": "human",
    "label": "product owner"
  }
}
```

The existing success response remains `201 Created` with an `id`:

```json
{
  "id": "11111111-2222-4333-8444-555555555555"
}
```

Completion and review use separate caller claims:

```http
POST /api/work-items/{id}/executions/{executionId}/complete
Origin: http://127.0.0.1:5280
If-Match: "7"
Content-Type: application/json

{
  "outcome": "succeeded",
  "summary": "The attempt completed.",
  "attribution": {
    "kind": "human",
    "label": "review operator"
  }
}
```

```http
POST /api/work-items/{id}/executions/{executionId}/review/success
Origin: http://127.0.0.1:5280
If-Match: "8"
Content-Type: application/json

{
  "criterionResults": [
    {
      "criterionId": "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee",
      "passed": true
    }
  ],
  "attribution": {
    "kind": "agent",
    "label": "quality agent"
  }
}
```

Plan agreement keeps both concurrency fields at their existing locations:

```http
POST /api/plans/{id}/agreement
Origin: http://127.0.0.1:5280
If-Match: "12"
Content-Type: application/json

{
  "expectedRevision": 11,
  "attribution": {
    "kind": "human",
    "label": "decision caller"
  }
}
```

The existing success response remains `200 OK` with an `id`.
The plan read then exposes the current `agreementAttribution`.

## Responses and stored attribution

Write responses keep their current operation result shapes.
For example, work item and execution writes still return an `id`.
The server stores the supplied attribution with each corresponding audit event.
It commits attribution and the existing state change in the same transaction.
Invalid attribution fails before the operation changes records or writes audit events.

Read models add action-specific attribution fields where they expose attribution history.
Use the same object shape for each field.
The server adds `source` to read objects; clients must not send it.

```json
{
  "kind": "agent",
  "label": "copilot",
  "source": "caller"
}
```

`source` is `caller` for a new caller-supplied value and `legacy` for a historical projection.
Read `kind` may also be `unknown`.
An unknown legacy value uses `"kind": "unknown"` and `"label": null`.
Use `unknown` when stored data cannot support a reliable role claim.
Never infer a label from an actor ID, display name, provider, or model.
Never describe a caller claim as authenticated or verified.

Keep distinct action attribution separate:

| Read model | Attribution fields |
|---|---|
| Plan | `agreementAttribution` for the current agreement. |
| Execution history | `startAttribution` and nullable `completionAttribution`. |
| Review history | `reviewAttribution`. |
| Knowledge revision history | Required per-revision `attribution` beside the preserved historical `actor` field. |
| Other write events | Store the request's `attribution` on each audit event. |

Knowledge writes store caller attribution in audit events.
The revision-history contract requires each revision's caller claim or explicit unknown legacy attribution.
Preserve historical `actor` strings without treating them as verified identities.

Do not replace execution-start attribution when another caller completes the attempt.
Do not replace completion attribution when another caller reviews the attempt.
Plan agreement and withdrawal record process decisions, not human identity authorization.
Any caller kind can agree or withdraw when record and concurrency rules pass.
Do not infer verified self-review or independence from kind, label, or equal values.
After migration, any caller can complete a pending execution without executor identity,
actor, or profile lookups.
Any caller can review a pending execution without reviewer identity, active actor,
or profile lookups.
Keep the current attempt, completion, criteria, hierarchy, recovery, and review checks.

### History compatibility

Preserve existing snapshots, IDs, timestamps, revisions, provider/model values, and audit entries.
Do not rewrite historical event payloads to add caller claims.
Keep existing actor IDs and known legacy roles in their current legacy fields.
Keep old values even when their actors are now inactive or unavailable.
Keep migrated `InProgress` executions completable and pending reviews reviewable.
These operations must not require provisioned actors, profiles, or actor lookups.
Project known legacy roles with `source: "legacy"` only when stored data supports them.
Project unavailable roles as `kind: "unknown"` with `source: "legacy"`.
Do not resolve old IDs into new labels.

Keep `executorId`, `executorKind`, `reviewerId`, and plan `agreedBy` as deprecated read fields.
Return their stored historical values when present.
Return `null` when an attribution-only record has no corresponding legacy value.
Keep `isSelfReview` as a deprecated historical claim.
Preserve its old Boolean value without calling it verified.
Return `null` for new reviews because the new contract does not compare identities.
Keep the fields in read responses during this compatibility period.

Add these action fields without merging the historical fields:

```json
{
  "startAttribution": {
    "kind": "agent",
    "label": "copilot",
    "source": "caller"
  },
  "completionAttribution": {
    "kind": "human",
    "label": null,
    "source": "caller"
  }
}
```

For an open execution, `completionAttribution` is `null`.
For a plan without a current agreement, `agreementAttribution` is `null`.
For a completed legacy execution without reliable completion attribution, return `unknown`.
For a legacy review, preserve `isSelfReview` as a historical claim.
New reviews return `isSelfReview: null` and separate `reviewAttribution`.
Do not copy the executor's attribution into a completion or review attribution field.
Keep `provider` and `model` unchanged in execution history.

An execution history response keeps its existing `items` envelope.
Each item adds the two separate fields shown above.
An agreement response keeps its existing `id` body.
A plan read adds `agreementAttribution` beside its existing agreement fields.

## Error contract

Errors use `application/problem+json` and the existing ProblemDetails shape.
Responses contain `type`, `title`, `status`, `code`, and `traceId`.
`detail` may explain a safe validation failure.

```json
{
  "type": "https://cylon.local/problems/invalid_attribution",
  "title": "Attribution is required and must be valid.",
  "status": 400,
  "code": "invalid_attribution",
  "traceId": "request-trace-id"
}
```

| Condition | Status and code |
|---|---|
| Missing or invalid `attribution`, without an obsolete identity field | `400 invalid_attribution`. |
| Execution metadata has an invalid type or value for its attribution kind | `400 invalid_execution_metadata`. |
| An audited write contains `actorId`, `executorId`, `reviewerId`, or `agreedBy` | `400 legacy_attribution_not_supported`, whether or not `attribution` is present. |
| Invalid work-item or plan data | `400 invalid_request`. |
| Invalid knowledge data | `400 invalid_knowledge_request`. |
| An unsafe request omits `Origin` | `400 same_origin_required`. |
| An unsafe request has duplicate, malformed, or nonmatching `Origin` values | `400 cross_origin_request`. |
| Missing `If-Match` | `428 precondition_required`. |
| Malformed `If-Match` | `400 invalid_precondition`. |
| Stale work-item version or plan aggregate version | `412 stale_version`. |
| Stale plan content revision in `expectedRevision` | `400 invalid_request`. |
| Stale knowledge revision | `412 stale_knowledge_revision`. |
| Lifecycle, dependency, hierarchy, or review conflict | `409 business_rule_violation` or `409 knowledge_conflict`. |
| Missing work, plan, or actor resource | `404 not_found`. |
| Missing knowledge document | `404 knowledge_not_found`. |
| Unsupported JSON content type | `415 json_required`. |
| Retired actor provisioning or selection route | `410 actor_api_retired`. |
| Rejected request host | `400 invalid_host`. |
| Unexpected operation failure | `500 internal_error` or `500 knowledge_error`. |

The server does not return `configured_actor_missing` for new attribution writes.
The server checks for obsolete identity fields before other attribution validation.
It rejects invalid attribution before persistence, with no partial state or audit write.

## Endpoint inventory

This inventory covers the business routes registered by the current source.
Check the running OpenAPI document before using a deployed build.
Every route marked **audited write** requires top-level `attribution`.
Every route marked **query-only POST** accepts its existing query body without attribution.
Query-only POST requests do not create audit events.
They still require JSON and the matching Origin.

### Work items, executions, and reviews

| Method and route | Classification |
|---|---|
| `POST /api/work-items` | Audited write: create an item. |
| `GET /api/work-items` | Read: list items. |
| `GET /api/work-items/{id}` | Read: get an item. |
| `POST /api/work-items/{id}/ready` | Audited write: mark ready. |
| `POST /api/work-items/{id}/unblock` | Audited write: unblock. |
| `POST /api/work-items/{id}/cancel` | Audited write: cancel. |
| `PUT /api/work-items/{id}/dependencies` | Audited write: replace dependencies. |
| `PUT /api/work-items/{id}/verification-criteria` | Audited write: replace criteria. |
| `POST /api/work-items/{id}/decomposition` | Audited write: create child items. |
| `POST /api/work-items/{id}/executions` | Audited write: start an execution. |
| `POST /api/work-items/{id}/executions/{executionId}/complete` | Audited write: complete an execution. |
| `GET /api/work-items/{id}/executions` | Read: execution history. |
| `POST /api/work-items/{id}/executions/{executionId}/review/success` | Audited write: review success. |
| `POST /api/work-items/{id}/executions/{executionId}/review/failure` | Audited write: review failure. |
| `POST /api/work-items/{id}/executions/{executionId}/review/decompose` | Audited write: review and create recovery children. |
| `GET /api/work-items/{id}/reviews` | Read: review history. |

The three review writes keep their current criteria and recovery fields.
Their `attribution` belongs at the request root.
Completion and review attribution stay separate from execution-start attribution.

### Plans

| Method and route | Classification |
|---|---|
| `POST /api/plans` | Audited write: create a plan. |
| `GET /api/plans` | Read: list plans. |
| `GET /api/plans/{id}` | Read: get a plan. |
| `PUT /api/plans/{id}/title` | Audited write: set the title. |
| `PUT /api/plans/{id}/body` | Audited write: set the body. |
| `POST /api/plans/{id}/checklist` | Audited write: add a checklist item. |
| `PUT /api/plans/{id}/checklist/{itemId}` | Audited write: edit a checklist item. |
| `DELETE /api/plans/{id}/checklist/{itemId}` | Audited write: remove a checklist item. |
| `PUT /api/plans/{id}/checklist/order` | Audited write: reorder checklist items. |
| `PUT /api/plans/{id}/checklist/{itemId}/checked` | Audited write: set checklist state. |
| `POST /api/plans/{id}/agreement` | Audited write: record agreement. |
| `POST /api/plans/{id}/withdrawal` | Audited write: withdraw agreement. |
| `POST /api/plans/{id}/close` | Audited write: close a plan. |
| `POST /api/plans/{id}/abandon` | Audited write: abandon a plan. |

Keep `expectedRevision` in each existing plan mutation body.
Keep the quoted aggregate version in `If-Match`.
Agreement and withdrawal accept either attribution kind.
They do not authorize a person or add an approval gate.
Expose current agreement attribution as `agreementAttribution`.
Keep `agreedRevision`, `agreedAt`, and historical `agreedBy` values unchanged.

### Knowledge

| Method and route | Classification |
|---|---|
| `GET /api/knowledge/documents` | Read: list documents. |
| `GET /api/knowledge/documents/by-reference` | Read: get a document revision or range. |
| `GET /api/knowledge/documents/by-reference/revisions` | Read: list revision history. |
| `POST /api/knowledge/search` | Query-only POST: search the corpus. |
| `POST /api/knowledge/relationships/query` | Query-only POST: read relationships. |
| `POST /api/knowledge/relationships/history` | Query-only POST: read relationship history. |
| `POST /api/knowledge/relationships/source-impact` | Query-only POST: trace source impact. |
| `POST /api/knowledge/relationships/path` | Query-only POST: find a relationship path. |
| `POST /api/knowledge/relationships/shared-sources` | Query-only POST: find shared sources. |
| `POST /api/knowledge/concepts` | Audited write: create a concept. |
| `PUT /api/knowledge/concepts/{id}` | Audited write: update a concept. |
| `POST /api/knowledge/concepts/{id}/move` | Audited write: move a concept. |

Add `attribution` to the root of concept mutation request bodies.
Keep each existing search and relationship request body unchanged.
Keep knowledge revision ETags and existing conditional-write rules.
Revision history must expose per-revision attribution without replacing each historical `actor` value.

### Work actors and local controls

| Method and route | Classification |
|---|---|
| `POST /api/work-actors/humans` | Retired: return `410 actor_api_retired`. |
| `GET /api/work-actors/{id}` | Read: retain legacy actor inspection. |
| `GET /api/work-actors/browser` | Retired: return `410 actor_api_retired`. |
| `PUT /api/work-actors/browser` | Retired: return `410 actor_api_retired`. |
| `GET /_cylon/health` | Control read: retain the configured control-token check. |
| `POST /_cylon/shutdown` | Control operation: retain the configured control-token check. |

Control routes exist only when the host configures a control token.
They do not accept attribution.
Send `X-Cylon-Control-Token` only to a control route.
Do not send that token to work, plan, or knowledge routes.
No actor profile or agent provisioning route is added.

`GET /openapi`, `GET /openapi/v1.json`, and `GET /scalar` remain documentation reads.
The unmatched API fallback and unsupported-method responses remain transport errors.
Neither category accepts attribution.

## Legacy behavior and transport protections

`X-Cylon-Client` becomes optional and has no effect on attribution or permissions.
The server ignores its value and does not infer a role from it.
An old write without the JSON `attribution` object fails with `400 invalid_attribution`.
This code applies when the request contains none of the obsolete identity fields.
An old header cannot replace the required request field.
Ignore configured browser and agent actor selections for new writes.
Do not delete existing actor rows or selection configuration during migration.

Keep loopback binding, allowed-host validation, JSON content-type checks, and control-token checks.
Require exactly one `Origin` header on every unsafe API request.
Require that `Origin` match the request scheme, host, and effective port.
Reject a missing `Origin` with `400 same_origin_required`.
Reject duplicate, malformed, or nonmatching `Origin` values with `400 cross_origin_request`.
Apply this rule without checking `X-Cylon-Client` or attribution.
All clients, including browsers and command-line clients, must send the API origin.
Treat `Origin` only as a cross-origin request signal, never as authentication or identity.
The current boundary has no `Sec-Fetch-Site` check.
Do not make Fetch Metadata a requirement for this contract.
Do not use `Origin` or another transport property to choose `kind`.
Reject `actorId`, `executorId`, `reviewerId`, and `agreedBy` in audited write bodies.
Reject each field whether or not the request also contains `attribution`.
Do not compare these legacy fields with caller attribution or look up their actors.
Keep current `If-Match`, aggregate-version, plan-revision, and knowledge-revision checks.
Keep lifecycle, dependency, hierarchy, recovery, immutable-attempt, and one-review rules.
Keep audit writes atomic with their existing state changes.
Attribution does not make writes idempotent or safe to retry after an unknown response.

## Current implementation boundary

Work-item creation, readiness, unblocking, cancellation, dependency replacement,
verification-criteria replacement, and decomposition require root caller attribution.
These routes ignore `X-Cylon-Client` and do not infer or load an actor.
Their conditional mutations retain the quoted `If-Match` version check.

Plan create and mutation routes now parse root caller attribution.
Their OpenAPI metadata describes the required claim, same-origin boundary, and quoted `If-Match`.
Plan reads preserve historical `agreedBy` values and expose `agreementAttribution`.
Every plan mutation accepts caller context without configured actor lookup.
The plan domain preserves legacy actor contexts and records caller attribution on audit events.

Knowledge import and concept create, update, and move routes require root caller attribution.
They use the shared audited-request parser and do not require configured actor lookup.
Query-only knowledge POST routes still require matching Origin but do not require caller attribution.
Knowledge revision ETags and existing conditional-write rules remain active.

Execution start and completion require caller attribution and do not load actors or profiles.
Execution history exposes separate start and completion claims with nullable legacy executor fields.
Success, failure, and decomposition review writes use the shared audited-request parser.
They require root caller attribution and do not load a reviewer, actor, or profile.
Review history preserves legacy reviewer IDs and self-review values.
New reviews return a null legacy reviewer ID and self-review claim.
Their `reviewAttribution` remains separate from execution start and completion claims.
Actor provisioning and browser selection return `410 actor_api_retired`.
`GET /api/work-actors/{id}` remains available for historical actor reads.
Retired routes do not mutate actor data or repository configuration.
No other business write family remains outside this caller-attribution migration.
