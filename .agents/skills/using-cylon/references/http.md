# Local HTTP protocol

## Discover the API

Run commands from the target repository or linked worktree:

```sh
cylon status
# Run cylon start only when this repository needs its stopped API.
curl --silent --show-error --fail-with-body "$CYLON_URL/openapi/v1.json"
```

Use the address printed by successful `cylon start` or running `cylon status`.
Set `CYLON_URL` to that exact address without a trailing slash.
Do not hard-code a port or infer one from another repository.
Check the current OpenAPI paths, methods, schemas, and responses before requests.
Treat missing operations or incompatible schemas as blockers.
Use `$CYLON_URL/scalar` for the interactive reference.

The CLI supports only `init`, `start`, `status`, and `stop`.
Its output is human-readable, not JSON.
Do not invent CLI plan, work, knowledge, execution, or review commands.
Do not install packages automatically.

## Caller attribution and request boundaries

Every audited business write requires one root `attribution` object in its JSON body.
Keep existing operation fields beside `attribution`.
For atomic child operations, send attribution once at the request root.
Use lowercase `human` or `agent` for `attribution.kind`.
The optional `label` must be a nonblank string when present.
Omit `label` when no useful caller description exists.

```json
{
  "attribution": {
    "kind": "agent",
    "label": "copilot"
  }
}
```

The claim describes the request caller.
It does not authenticate a person, prove identity, or grant permission.
Human and agent kinds have the same application permissions.
Do not infer the kind from `Origin`, a browser, a profile, or other transport data.
Do not send `source`; the server adds it to read models.
Do not send `actorId`, `executorId`, `reviewerId`, or `agreedBy`.
`X-Cylon-Client` is optional and has no effect on attribution or permissions.
Do not use it to identify a human, agent, or actor.

Read attribution objects may contain `source: "caller"` or `source: "legacy"`.
Historical roles that cannot be established use `kind: "unknown"` and a null label.
Do not infer a historical label from an actor ID, display name, provider, or model.
Do not describe caller claims or legacy values as authenticated identities.

Every unsafe `/api` request requires exactly one matching `Origin` header.
Match the API scheme, host, and effective port.
Send `Content-Type: application/json` with every JSON POST, PUT, PATCH, or DELETE request.
Query-only POST requests still require `Origin`, but they do not require attribution.
Read requests do not require attribution or `Origin`.
Origin is a cross-origin signal, not authentication or identity.

Plan reads expose `agreementAttribution` beside legacy agreement fields.
Execution history exposes separate `startAttribution` and nullable `completionAttribution`.
Review history exposes `reviewAttribution` and preserves deprecated legacy fields.
Knowledge revision history exposes `attribution` for each revision and preserves its legacy `actor` field.
Unavailable historical claims use `kind: "unknown"`, `label: null`, and `source: "legacy"`.
Do not treat that legacy field as verified identity.
Do not merge start, completion, and review attribution.
New reviews do not verify self-review or reviewer independence.

Send a control token only to a configured `/_cylon` control route.
Never send `X-Cylon-Control-Token` to plan, work, or knowledge routes.
Control routes do not accept caller attribution.

## Current business route inventory

The current source registers these route families.
Use the running OpenAPI document as the contract for the target version.
Update this inventory when the source contract changes.

| Method and route | Use |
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
| `POST /api/plans` | Audited write: create a plan. |
| `GET /api/plans` | Read: list plans. |
| `GET /api/plans/{id}` | Read: get a plan. |
| `PUT /api/plans/{id}/title` | Audited write: change the title. |
| `PUT /api/plans/{id}/body` | Audited write: change the body. |
| `POST /api/plans/{id}/checklist` | Audited write: add a checklist item. |
| `PUT /api/plans/{id}/checklist/{itemId}` | Audited write: edit a checklist item. |
| `DELETE /api/plans/{id}/checklist/{itemId}` | Audited write: remove a checklist item. |
| `PUT /api/plans/{id}/checklist/order` | Audited write: reorder checklist items. |
| `PUT /api/plans/{id}/checklist/{itemId}/checked` | Audited write: set checklist state. |
| `POST /api/plans/{id}/agreement` | Audited write: record agreement. |
| `POST /api/plans/{id}/withdrawal` | Audited write: withdraw agreement. |
| `POST /api/plans/{id}/close` | Audited write: close a plan. |
| `POST /api/plans/{id}/abandon` | Audited write: abandon a plan. |
| `POST /api/knowledge/imports` | Audited write: import the configured bundle. |
| `GET /api/knowledge/documents` | Read: list documents. |
| `GET /api/knowledge/documents/by-reference` | Read: get a document or revision. |
| `GET /api/knowledge/documents/by-reference/revisions` | Read: list revisions. |
| `POST /api/knowledge/search` | Query-only POST: search the corpus. |
| `POST /api/knowledge/relationships/query` | Query-only POST: read relationships. |
| `POST /api/knowledge/relationships/history` | Query-only POST: read relationship history. |
| `POST /api/knowledge/relationships/source-impact` | Query-only POST: trace source impact. |
| `POST /api/knowledge/relationships/path` | Query-only POST: find a relationship path. |
| `POST /api/knowledge/relationships/shared-sources` | Query-only POST: find shared sources. |
| `POST /api/knowledge/concepts` | Audited write: create a concept. |
| `PUT /api/knowledge/concepts/{id}` | Audited write: update a concept. |
| `POST /api/knowledge/concepts/{id}/move` | Audited write: move a concept. |

`POST /api/work-actors/humans` returns `410 actor_api_retired`.
`GET /api/work-actors/browser` and `PUT /api/work-actors/browser` return the same error.
`GET /api/work-actors/{id}` remains available for legacy actor history.
Do not provision actors or select browser actors for current business writes.

`GET /openapi`, `GET /openapi/v1.json`, and `GET /scalar` are documentation reads.
`GET /_cylon/health` and `POST /_cylon/shutdown` require a configured control token.
The host may omit those control routes when it has no configured token.

## Conditional writes

Fetch the current detail before changing a plan, work item, or knowledge concept.
Preserve the complete quoted `ETag` value in `If-Match`.
Do not send weak tags, wildcards, lists, or unquoted integers.

| Record | Detail route | Conditional write |
|---|---|---|
| Plan | `GET /api/plans/{id}` | `If-Match` contains aggregate `version`; JSON also contains `expectedRevision`. |
| Work item | `GET /api/work-items/{id}` | `If-Match` contains aggregate `version`. |
| Knowledge concept | `GET /api/knowledge/documents/by-reference?reference=...` | `If-Match` contains document `revision`. |

Plan `revision` and aggregate `version` are different counters.
Use the detail body's `revision` for plan `expectedRevision`.
Include `expectedRevision` in every existing-plan mutation body.
Plan creation uses its creation fields and attribution without `If-Match` or `expectedRevision`.
Work-item mutation bodies do not use `expectedRevision`.
Knowledge updates and moves derive the expected revision from `If-Match`.
Do not add a JSON revision field to those knowledge requests.

Plan and work-item mutations return IDs without a new `ETag`.
Fetch their details again before the next write.
Knowledge writes return `id`, `reference`, `revision`, `contentHash`, and a revision `ETag`.
Use the new knowledge `ETag` for the next update or move.

## Errors and uncertain outcomes

Errors use `application/problem+json` with `code` and `traceId`.
Report the status, code, trace ID, affected record, and blocked action.
Do not expose secret values in reports.

| Status or code | Action |
|---|---|
| `400 invalid_attribution` | Supply one valid root attribution object. |
| `400 legacy_attribution_not_supported` | Remove obsolete identity fields from the entire write body. |
| `400 invalid_execution_metadata` | Match provider and model values to the attribution kind. |
| `400 same_origin_required` | Add the matching `Origin` header. |
| `400 cross_origin_request` | Use one valid API origin. |
| `400 invalid_precondition` | Use one quoted positive integer in `If-Match`. |
| `400 invalid_request` | Inspect field validation and plan `expectedRevision`. |
| `404` | Check the record or route. |
| `409` | Report the domain conflict and reconcile the requested action. |
| `412 stale_version` | Re-read the current detail and reconcile concurrent changes. |
| `412 stale_knowledge_revision` | Re-read the current knowledge revision. |
| `415 json_required` | Correct the JSON content type and body. |
| `428 precondition_required` | Fetch the detail and supply its quoted `ETag`. |
| `410 actor_api_retired` | Use caller attribution; retain actor routes only for legacy reads. |
| Transport error or `5xx` | Inspect current records before deciding what happened. |

Do not blindly retry a stale write.
Re-read the affected record and build a new request only when the change remains valid.
No idempotency keys protect creation requests.
Never blindly repeat a POST after an ambiguous response.
Use detail reads or paginated lists to identify possible results.
If you cannot identify the outcome, report uncertainty and stop that operation.
Do not bypass failures through SQLite, state files, actor seeding, or unsupported interfaces.
