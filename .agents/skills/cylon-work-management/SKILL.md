---
name: cylon-work-management
description: "Use when creating, preparing, decomposing, or inspecting Cylon work items, dependencies, verification criteria, or blocked transitions."
---

# Manage Cylon work

Read the [shared HTTP protocol](../using-cylon/references/http.md) first.
Use the agreed Cylon plan as the implementation boundary.

## API discovery

Get the dynamic loopback address from successful `cylon start` or running `cylon status` output.
Run `cylon start` if `cylon status` reports a stopped API.
Set `CYLON_URL` to that exact address without a trailing slash.
Check paths, methods, and schemas in the running API's `$CYLON_URL/openapi/v1.json` before requests:

```sh
curl --silent --show-error --fail-with-body "$CYLON_URL/openapi/v1.json"
```

## Procedure

1. List existing work through `GET /api/work-items?page=1&pageSize=25`.
2. Follow all pages before creating potentially duplicate work.
3. Read the selected item through `GET /api/work-items/{id}`.
4. Create only the work required by the agreed scope.
5. Record measurable verification criteria and real dependencies before readiness.
6. Use decomposition when separate child items improve verification or delegation.
7. Re-read the item before every existing-item mutation.
8. Request readiness only when the domain permits it.
9. Report the current stored status and verification evidence separately.

The API supports execution and review routes listed in its current OpenAPI document.
Do not invent direct work-status or `PlanId` operations that OpenAPI does not list.
Actor provisioning and browser-selection routes return `410 actor_api_retired`.
Legacy actor reads remain available.
Do not claim cancellation means completion.
If an unsupported transition is required, report the item ID, current status, and missing capability.
Do not change storage directly.

## Requests

Create one item:

```sh
curl -i --silent --show-error "$CYLON_URL/api/work-items" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -d '{"title":"Validate input","description":"Reject invalid input within the agreed plan scope.","kind":"implementation","attribution":{"kind":"agent","label":"copilot"}}'
```

Creation returns 201, `{"id":"<guid>"}`, and a `Location` header.
Kinds are `general`, `discovery`, `design`, `implementation`, and `documentation`.
Set `ITEM_ID` from the result.
Fetch its detail:

```sh
curl -i --silent --show-error "$CYLON_URL/api/work-items/$ITEM_ID"
```

The detail contains identity, title, description, version, status, kind, dependencies, and verification criteria.
Its remaining fields are `parentId`, `createdAt`, `updatedAt`, `currentExecutionId`, and `attemptCount`.
Set `ITEM_ETAG` to its quoted ETag.
Generate a new GUID for each new criterion's `id`.
Replace the example GUID before real use:

```sh
curl -i --silent --show-error -X PUT \
  "$CYLON_URL/api/work-items/$ITEM_ID/verification-criteria" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"verificationCriteria":[{"id":"a16713e1-96aa-49c3-9027-2d21cc9ea844","description":"Invalid input fails the validation test.","verificationMethod":"automated","verificationHint":"Run the focused validation test."}],"attribution":{"kind":"agent","label":"copilot"}}'
```

Successful existing-item mutations return 200 and `{"id":"<guid>"}`.
Re-read the item after setting criteria.
Replace `ITEM_ETAG` with the new quoted ETag before readiness:

```sh
curl -i --silent --show-error -X POST "$CYLON_URL/api/work-items/$ITEM_ID/ready" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" -d '{"attribution":{"kind":"agent","label":"copilot"}}'
```

| Method and suffix after `/api/work-items/{id}` | JSON body |
|---|---|
| `PUT /dependencies` | `{"dependencies":["<existing-item-guid>"],"attribution":{"kind":"agent"}}` |
| `POST /cancel` | `{"reason":"The user removed this scope.","attribution":{"kind":"agent"}}` |
| `POST /decomposition` | `{"children":[{"referenceId":"<new-guid>","parentId":"<parent-guid>","title":"Child","description":"Bounded scope","kind":"implementation","dependencies":[],"verificationCriteria":[]}],"attribution":{"kind":"agent"}}` |

Dependency and criteria writes replace the complete arrays.
Preserve entries that must remain.
Decomposition uses temporary child `referenceId` GUIDs, not an `id` property.
Parent and dependency references can target the root or another child reference.
The server replaces child references with generated IDs.
Decomposition returns `{"ids":["<guid>"]}`.
Read the created children before using their stored identities.

Work lists return `page`, `pageSize`, `totalCount`, `unfilteredTotalCount`, `totalPages`, and `items`.
Optional filters are `status`, `kind`, and `parentId`.
Read server errors instead of guessing that a status transition succeeded.
