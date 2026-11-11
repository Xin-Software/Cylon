# Local HTTP protocol

## Discovery

Use the address printed by successful `cylon start` or running `cylon status` output.
Set `CYLON_URL` to that exact address, without a trailing slash.
Run these commands from the target repository:

```sh
cylon status
# Run cylon start if the initialized repository's API is stopped.
curl --silent --show-error --fail-with-body "$CYLON_URL/openapi/v1.json"
```

Check the current document before using the examples.
Inspect referenced component schemas, not only path names.
Treat missing operations or incompatible schemas as blockers.
Use `/scalar` at the same address for the interactive reference.

The API uses camel-case JSON properties and string enum values.
Record identifiers use GUID strings.
The client label selects configured audit attribution; it does not authenticate callers.
Never change the label to impersonate a human.
Never send a control token to work, plan, or knowledge routes.

## Requests

Send `X-Cylon-Client: agent` and `Content-Type: application/json` with every mutation.
Send these headers for JSON search and relationship POST requests too.
Send `{}` when an operation requires an empty JSON object.
Capture the HTTP status, response headers, and body.
The examples use `curl -i` to expose them.

Before changing an existing record, fetch its current detail.
Preserve the complete quoted `ETag` value in `If-Match`.
Do not send weak tags, wildcards, lists, or unquoted integers.

| Record | Detail route | Conditional write |
|---|---|---|
| Plan | `GET /api/plans/{id}` | `If-Match` contains aggregate version; JSON also contains `expectedRevision`. |
| Work item | `GET /api/work-items/{id}` | `If-Match` contains aggregate version. |
| Knowledge concept | `GET /api/knowledge/documents/by-reference?reference=...` | `If-Match` contains document revision. |

Plan `revision` and aggregate `version` are different counters.
Use the detail body's `revision` for `expectedRevision`.
Knowledge updates and moves derive their expected revision from the header, not a JSON field.
Plan and work mutations return IDs without a new ETag.
Fetch their details again before the next write.
Knowledge writes return `id`, `reference`, `revision`, `contentHash`, and a revision ETag.

## Failures and uncertain outcomes

Errors use ProblemDetails with `code` and `traceId`.
Report the status, code, trace ID, affected record, and blocked action.
Do not expose secret values in reports.

| Status or condition | Action |
|---|---|
| 400 | Inspect validation errors, including stale plan content revisions. |
| 404 | Check the record, route, or missing configured actor. |
| 409 | Report the domain conflict; reconcile the requested action. |
| 412 | Re-read the current detail and reconcile concurrent changes. |
| 428 | Fetch the detail and supply its quoted ETag. |
| 415 | Correct the JSON content type and body. |
| Transport error or 5xx | Inspect current records before deciding what happened. |

Never blindly retry a stale write.
After reconciliation, build a new request only if the intended change remains valid.
Plan, work-item, and concept creation requests do not have idempotency keys.
Never blindly repeat a POST after an ambiguous response.
Use detail reads or paginated lists to identify possible results.
If you cannot identify the outcome, report uncertainty and stop that operation.

Knowledge bundle imports use durable client-supplied submission IDs.
Identical submission retries return the same preview; different input under that ID returns 409.
Read import status by submission ID after an uncertain response.
Committed apply retries return the original outcome without duplicate effects.
Stale or expired previews require a new submission ID.

Do not bypass failures through SQLite, state files, actor seeding, or unsupported internal interfaces.
