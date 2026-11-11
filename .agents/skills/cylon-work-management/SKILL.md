---
name: cylon-work-management
description: "Use for delegated Cylon execution and review, or to create, prepare, decompose, and inspect work items, dependencies, and criteria."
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

## Execute and review delegated work

Confirm that the plan remains agreed at the supplied revision.
Confirm the item, criteria, dependencies, status, and current execution ID.
Read the current item before every mutation.
Use its current quoted ETag in `If-Match` for every item mutation.
Send `X-Cylon-Client: agent` and `Content-Type: application/json` with every mutation.
The client label selects configured attribution and does not authenticate the agent.

Preserve each known runtime provider or model value exactly.
Send the literal `unknown` for each unavailable field independently.
Never infer concrete values from profile defaults or `Auto`.
Unknown metadata does not block tracking or assigned implementation.
Do not start an execution or silently implement while the item remains `ready`.
Start only from `ready` or `rejected`, with every dependency `done`.
Start the execution before assigned implementation begins.

When neither value is available, send this request:

```sh
curl -i --silent --show-error -X POST "$CYLON_URL/api/work-items/$ITEM_ID/executions" \
  -H 'X-Cylon-Client: agent' -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"provider":"unknown","model":"unknown"}'
```

Use this metadata rule for each agent attempt:

| Runtime metadata | Provider value | Model value |
|---|---|---|
| Both fields unavailable | `"unknown"` | `"unknown"` |
| Provider known; model unavailable | `"example-provider"` | `"unknown"` |
| Provider unavailable; model known | `"unknown"` | `"example-model"` |

`example-provider` and `example-model` are synthetic values.
Replace them with known runtime values when available.

Read the item after each successful write to obtain its new ETag.
Save the returned execution ID for completion, review, and handoffs.
Before assigned implementation starts, verify stored `inProgress` and the matching `currentExecutionId`.
For continuing work, verify the existing execution owner and ID before resuming implementation.
Stop implementation and report a blocker if these checks fail.
Use these routes and bodies for the remaining lifecycle operations:

| Operation | Route | JSON body |
|---|---|---|
| Complete | `POST /api/work-items/{id}/executions/{executionId}/complete` | `{"outcome":"succeeded","summary":"Verified the assigned changes."}` |
| Review success | `POST /api/work-items/{id}/executions/{executionId}/review/success` | `{"criterionResults":[{"criterionId":"<criterion-guid>","passed":true}]}` |
| Review failure | `POST /api/work-items/{id}/executions/{executionId}/review/failure` | `{"recoveryDecision":"retry","cause":"The attempt failed.","recommendation":"Retry after correction.","recoveryReason":null}` |
| Review and decompose | `POST /api/work-items/{id}/executions/{executionId}/review/decompose` | See the request below. |

Send this body to review a failed execution and create recovery children atomically:

```json
{
  "cause": "The attempt failed.",
  "recommendation": "Split the remaining work.",
  "recoveryReason": "The remaining scope is clear.",
  "resolutionIsClear": true,
  "children": [{
    "id": "<new-child-guid>",
    "parentId": "<item-guid>",
    "title": "Complete the remaining work",
    "description": "Complete the bounded recovery scope.",
    "kind": "implementation",
    "dependencies": [],
    "verificationCriteria": [{
      "id": "<new-criterion-guid>",
      "description": "The reviewer confirms the recovery scope.",
      "verificationMethod": "manual",
      "verificationHint": "Review the completed child."
    }]
  }]
}
```

Replace every placeholder with a valid stored or new GUID.

Use `succeeded`, `failed`, or `abandoned` as the completion outcome.
Every completion moves the item to `awaitingReview`, never directly to `done`.
Complete the execution before requesting a review.
Require a reviewer who did not implement the work.
Have the independent reviewer record the review outcome.
Record a successful review only after the reviewer checks every current criterion.
Send exactly one `criterionResults` entry for every criterion ID.
All passing results permit `done` only when every child branch is closed.
Any failed criterion records `rejected` and allows another attempt.
For failed or abandoned executions, record cause, recommendation, and recovery decision.
Use `retry` to return the reviewed item to `ready`.
Use `unresolved` with a recovery reason to move the reviewed item to `blocked`.
Use `cancel` with a recovery reason to move the reviewed item to `cancelled`.
Use the atomic review-and-decompose route when recovery needs new child work.
After resolving a blocked cause, re-read the item before `POST /api/work-items/{id}/unblock` with `{}`.
Before implementing recovery work, start its execution and verify stored `inProgress` under the same metadata requirements.
Read `GET /api/work-items/{id}/executions` and `GET /api/work-items/{id}/reviews` to verify stored history.
Report the stored item status, execution ID, review ID, and any blocker.
Do not claim independent actor attribution when agent requests share a configured actor.

It cannot provision actors or link work through `PlanId`.
Do not invent endpoints for unsupported operations.
Do not claim cancellation means completion.
If an unsupported transition is required, report the item ID, current status, and missing capability.
Do not change storage directly.

## Requests

Create one item:

```sh
curl -i --silent --show-error "$CYLON_URL/api/work-items" \
  -H 'X-Cylon-Client: agent' -H 'Content-Type: application/json' \
  -d '{"title":"Validate input","description":"Reject invalid input within the agreed plan scope.","kind":"implementation"}'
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
  -H 'X-Cylon-Client: agent' -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"verificationCriteria":[{"id":"a16713e1-96aa-49c3-9027-2d21cc9ea844","description":"Invalid input fails the validation test.","verificationMethod":"automated","verificationHint":"Run the focused validation test."}]}'
```

Successful existing-item mutations return 200 and `{"id":"<guid>"}`.
Re-read the item after setting criteria.
Replace `ITEM_ETAG` with the new quoted ETag before readiness:

```sh
curl -i --silent --show-error -X POST "$CYLON_URL/api/work-items/$ITEM_ID/ready" \
  -H 'X-Cylon-Client: agent' -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" -d '{}'
```

| Method and suffix after `/api/work-items/{id}` | JSON body |
|---|---|
| `PUT /dependencies` | `{"dependencies":["<existing-item-guid>"]}` |
| `POST /cancel` | `{"reason":"The human removed this scope."}` |
| `POST /decomposition` | `{"children":[{"referenceId":"<new-guid>","parentId":"<parent-guid>","title":"Child","description":"Bounded scope","kind":"implementation","dependencies":[],"verificationCriteria":[]}]}` |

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
