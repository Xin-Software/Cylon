---
name: cylon-work-management
description: "Use Cylon to prepare work items, track executions, record reviews, and recover blocked or failed work."
---

# Manage Cylon work

Read the shared [HTTP protocol](../using-cylon/references/http.md) first.
Discover the API with [using-cylon](../using-cylon/SKILL.md#api-discovery).
List items with `GET /api/work-items?page=1&pageSize=25`. Follow pagination.
Read the item and its current ETag before each mutation.

## Current work, execution, and review routes

Every listed write requires root `attribution`, matching `Origin`, and JSON.
Existing-item writes also require `If-Match`.
Creation does not require `If-Match`.

| Method and route | Operation |
|---|---|
| `POST /api/work-items` | Create an item. |
| `GET /api/work-items` | List items. |
| `GET /api/work-items/{id}` | Read an item and its `ETag`. |
| `POST /api/work-items/{id}/ready` | Mark ready. |
| `POST /api/work-items/{id}/unblock` | Unblock. |
| `POST /api/work-items/{id}/cancel` | Cancel. |
| `PUT /api/work-items/{id}/difficulty` | Set the first difficulty rating. |
| `PUT /api/work-items/{id}/dependencies` | Replace dependencies. |
| `PUT /api/work-items/{id}/verification-criteria` | Replace criteria. |
| `POST /api/work-items/{id}/decomposition` | Create child items. |
| `POST /api/work-items/{id}/executions` | Start an execution. |
| `POST /api/work-items/{id}/executions/{executionId}/complete` | Complete an execution. |
| `GET /api/work-items/{id}/executions` | Read execution history. |
| `POST /api/work-items/{id}/executions/{executionId}/review/success` | Review a successful execution. |
| `POST /api/work-items/{id}/executions/{executionId}/review/failure` | Review a failed execution. |
| `POST /api/work-items/{id}/executions/{executionId}/review/decompose` | Review failure and create recovery children. |
| `GET /api/work-items/{id}/reviews` | Read review history. |

`attribution.kind` accepts lowercase `human` or `agent`.
The optional `label` describes the caller and does not authenticate it.
Human and agent callers have the same work permissions.
Do not use actor IDs or `X-Cylon-Client` to select an identity.
Actor provisioning and browser-selection routes return `410 actor_api_retired`.
Legacy actor reads remain available.

## Create and prepare work

Set `CYLON_URL` from successful `cylon start` or running `cylon status`.
The address has a dynamic port.
Do not hard-code it.
These examples assume that API discovery checked the current OpenAPI schemas.

### Difficulty rubric

Rate the reasoning needed to deliver the item's full outcome from its current scope and Plan.
Use the hardest part that can affect the outcome.
Priority and duration are separate.

| Rating | Use when |
|---|---|
| Low (`low`) | The Plan is clear, and the implementation follows an established pattern within a module. Existing Standards directly guide the change. |
| Medium (`medium`) | The Plan is clear, and the work requires several coordinated changes or familiar decisions about a module interface. |
| High (`high`) | The work requires substantial investigation to resolve Plan questions, change shared interfaces, or verify behaviour across several modules. |
| Very high (`veryHigh`) | The Plan leaves major behaviour decisions open, or the work requires novel trade-offs about seams with system-wide effects. |

Supply a rating for every item you create with agent attribution.
Human callers can omit the rating.
List and detail responses use `null` for an unrated item.

Create one item:

```sh
curl -i --silent --show-error "$CYLON_URL/api/work-items" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -d '{"planId":"<plan-guid>","title":"Validate input","description":"Reject invalid input within the agreed plan scope.","kind":"implementation","difficulty":"low","attribution":{"kind":"agent","label":"copilot"}}'
```

Replace the example `planId` with the selected plan ID.
For an intentionally unlinked item, omit the field or send `null`.
The API checks the GUID format and rejects empty GUIDs.
Confirm the referenced plan exists before linking work.
The API has no operation to change an item's plan.
Children inherit the plan ID of their parent.
Dependencies must have the same plan ID.

Creation returns `201 Created`, an ID, and a `Location` header.
Work-item kinds are `general`, `discovery`, `design`, `implementation`, and `documentation`.
Read the item and capture its quoted `ETag`:

```sh
curl -i --silent --show-error "$CYLON_URL/api/work-items/$ITEM_ID"
```

The detail includes identity, title, description, version, status, kind, dependencies, and criteria.
It also includes difficulty, parent, timestamps, current execution, and attempt count.
Use its `ETag` in `If-Match` for the next mutation.

Replace verification criteria with one complete array:

```sh
curl -i --silent --show-error -X PUT \
  "$CYLON_URL/api/work-items/$ITEM_ID/verification-criteria" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"verificationCriteria":[{"id":"a16713e1-96aa-49c3-9027-2d21cc9ea844","description":"The API rejects invalid input.","verificationMethod":"automated","verificationHint":"Run the focused validation test."}],"attribution":{"kind":"agent","label":"copilot"}}'
```

Generate a GUID for each new criterion.
Preserve the IDs of retained criteria because this operation replaces the full array.
Read the item again and use its new quoted `ETag`.

Mark the item ready:

```sh
curl -i --silent --show-error -X POST "$CYLON_URL/api/work-items/$ITEM_ID/ready" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"attribution":{"kind":"agent","label":"copilot"}}'
```

Read the item again and confirm its stored status.
Every later mutation needs the newest `ETag`.
Dependencies and criteria replace their complete arrays.
Preserve entries that must remain.
Decomposition uses temporary child `referenceId` values, not an `id` property.
The server replaces child references with generated IDs.
Read created children before using their stored identities.

Rate every agent-created child from its own scope.
The parent keeps its rating.
The API rejects the entire request if an agent-created child omits its rating or a child has an invalid rating.

For example, rate a child that adds a validation rule in an existing module as Low:

```json
{
  "attribution": { "kind": "agent" },
  "children": [
    {
      "referenceId": "22222222-2222-4222-8222-222222222222",
      "parentId": "33333333-3333-4333-8333-333333333333",
      "title": "Add the validation rule",
      "description": "Follow the validation pattern in the module.",
      "kind": "implementation",
      "difficulty": "low",
      "dependencies": [],
      "verificationCriteria": []
    }
  ]
}
```

Replace `parentId` with the parent item's ID.

## Confirm difficulty before delegation

Before you hand off a work item, read its detail and confirm it is eligible for delegation.
Check that it is Ready or Rejected, has no pending execution or review, and all its dependencies are Done.
If it has a rating, use the saved value.
If it is unrated, use the [difficulty rubric](#difficulty-rubric) to choose a rating.
Save it with the quoted ETag from the detail response:

```sh
curl -i --silent --show-error -X PUT "$CYLON_URL/api/work-items/$ITEM_ID/difficulty" \
  -H "Origin: $CYLON_URL" -H "If-Match: $ITEM_ETAG" -H 'Content-Type: application/json' \
  -d '{"difficulty":"medium","attribution":{"kind":"agent"}}'
```

Read the item again to confirm its saved rating and recheck eligibility before handoff.
After a conflict, stale version, or uncertain write, read the item again before you decide whether to retry.
If another caller saved a rating, use that value.
If the item is still unrated and eligible, use its current scope and ETag before you retry.
Pause handoff if Cylon cannot confirm a saved rating or the item is no longer eligible.

## Resolve the model route at handoff

After you confirm the saved difficulty, read `GET /api/work-items/{id}/handoff`.
Use the ID of the work item you will delegate, including when it is a child.
If Cylon rejects the handoff, read the item again before you decide how to proceed.
When `model` is null, use the harness default without a model override or a model-selection prompt.
A configured model carries the workspace's `strictModelEnforcement` setting.

## Start, complete, and review an execution

Execution starts require a ready or rejected item without a pending execution or review.
Dependencies must be complete before an execution starts.
Agent starts require nonblank `provider` and `model` strings.
Use the actual provider and model values selected for this run.
Send the literal `unknown` for each unavailable value.
Keep a known value when the other value is unknown.
Do not infer values from profile defaults or `Auto`.
Use `Auto` only when the user explicitly approved that value.
Human starts may omit provider and model or send them as `null`.

Start an agent execution with the current item `ETag`:

```sh
curl -i --silent --show-error -X POST \
  "$CYLON_URL/api/work-items/$ITEM_ID/executions" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"provider":"<provider selected for this run>","model":"<model selected for this run>","attribution":{"kind":"agent","label":"copilot"}}'
```

Replace both metadata placeholders with the actual supplied values.
Do not submit placeholder text as execution metadata.
Starting an execution moves the item to `inProgress`.
Read the item and execution history after the start.
Confirm the stored status is `inProgress` and the current execution ID matches.

Complete the current execution using the newest item `ETag`:

```sh
curl -i --silent --show-error -X POST \
  "$CYLON_URL/api/work-items/$ITEM_ID/executions/$EXECUTION_ID/complete" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"outcome":"succeeded","summary":"The attempt completed.","attribution":{"kind":"agent","label":"copilot"}}'
```

Completion attribution is separate from start attribution.
Every completion outcome moves the item to `awaitingReview`.
Read the item and execution history after completion.
Confirm the item is `awaitingReview` and history stores the outcome, summary, and completion attribution.
Execution completion and review use separate operations.

Review a successful execution with exactly one result per current criterion:

```sh
curl -i --silent --show-error -X POST \
  "$CYLON_URL/api/work-items/$ITEM_ID/executions/$EXECUTION_ID/review/success" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $ITEM_ETAG" \
  -d '{"criterionResults":[{"criterionId":"<criterion-guid>","passed":true}],"attribution":{"kind":"agent","label":"copilot"}}'
```

Replace the criterion placeholder with a real criterion ID.
Include every criterion exactly once.
An omitted, duplicate, or extra criterion result fails validation without recording a review.
Any failed result records `rejected`.
The review records `done` only when every result passes and all child branches meet completion rules.
Caller kind, label, and matching values do not prove independent review.
Read the item, execution history, and review history after each review.
Report `done` only after those reads confirm the valid review and stored item status.
An item rejected after a failed criterion review can start another execution.

Use `/review/failure` for failed or abandoned executions.
Supply `recoveryDecision`, `cause`, and `recommendation`.
`unresolved` and `cancel` decisions also require `recoveryReason`.
Use `/review/decompose` for an atomic failure review and recovery-child creation.
That request also requires `cause`, `recommendation`, `recoveryReason`, `resolutionIsClear`, and complete child specifications.

For example, rate a recovery child that needs coordinated fixes as Medium:

```json
{
  "attribution": { "kind": "agent" },
  "cause": "The tests found inconsistent validation.",
  "recommendation": "Align validation before retrying.",
  "recoveryReason": "The tests identify the affected paths.",
  "resolutionIsClear": true,
  "children": [
    {
      "id": "22222222-2222-4222-8222-222222222222",
      "parentId": "33333333-3333-4333-8333-333333333333",
      "title": "Align validation",
      "description": "Use the shared validation rule for both paths.",
      "kind": "implementation",
      "difficulty": "medium",
      "dependencies": [],
      "verificationCriteria": []
    }
  ]
}
```

Replace `parentId` with the reviewed item ID.
`retry` moves the item to `ready`.
`unresolved` moves the item to `blocked`.
`cancel` moves the item to `cancelled`.
Decomposition moves the parent to `ready` and adds the new children as prerequisites.
Check the item and review history after recovery.
Read the current execution ID and stored state after starting a retry or recovery execution.
Review attribution is separate from start and completion attribution.

There is no direct done-status route.
Only a valid review can set `done`.
Do not claim cancellation means completion.
Do not claim execution or review success without reading the stored result.

## Conditional writes and reconciliation

Use the quoted current item `ETag` in every existing-item write.
Do not add `expectedRevision` to a work-item request.
Successful mutations return an ID without a new `ETag`.
Fetch the item again before the next mutation.

On `412 stale_version`, fetch the item and reconcile concurrent changes.
On `428 precondition_required`, fetch the item and send its current `ETag`.
On `409`, report the domain conflict and stop the blocked action.
On a transport error or `5xx`, inspect item and execution history first.
Never blindly repeat a POST after an ambiguous response.
No idempotency key protects creation or execution requests.

Work lists return `page`, `pageSize`, `totalCount`, `unfilteredTotalCount`, `totalPages`, and `items`.
Optional filters are `status`, `kind`, and `parentId`.
Use only the operations in the running OpenAPI contract.
Report the item ID, current status, and missing capability for unsupported transitions.
Do not change storage directly.
