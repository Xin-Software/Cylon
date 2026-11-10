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
Every unsafe `/api` request requires exactly one `Origin` header that matches the API scheme, host, and effective port.
Missing Origin returns `400 same_origin_required`.
Duplicate, malformed, or nonmatching Origin returns `400 cross_origin_request`.
Legacy audited writes temporarily require `X-Cylon-Client: browser` or `X-Cylon-Client: agent`.
This label selects configured audit attribution; it does not authenticate callers.
Query-only POST requests do not require the client label.
The browser actor-selection PUT also does not require the client label.
Never change the label to impersonate a human.
Never send a control token to work, plan, or knowledge routes.

## Requests

Send the matching `Origin` with every unsafe API request, regardless of its client label.
Send `Content-Type: application/json` with every JSON POST, PUT, PATCH, or DELETE request.
Send the legacy client label only with audited writes.
Do not send it with query-only POST requests.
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
No idempotency keys protect creation requests.
Never blindly repeat a POST after an ambiguous response.
Use detail reads or paginated lists to identify possible results.
If you cannot identify the outcome, report uncertainty and stop that operation.

Do not bypass failures through SQLite, state files, actor seeding, or unsupported internal interfaces.
