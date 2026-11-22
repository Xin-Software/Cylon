---
name: cylon-work-management
description: "Use Cylon to prepare work items, track executions, record reviews, and recover blocked or failed work."
---

# Manage Cylon work

Read the shared [HTTP protocol](../using-cylon/references/http.md) first.
Use the agreed Cylon plan as the implementation boundary.
Discover the API with [using-cylon](../using-cylon/SKILL.md#api-discovery).

## Procedure

1. List existing work through `GET /api/work-items?page=1&pageSize=25`.
2. Follow every page before creating potentially duplicate work.
3. Read the selected item through `GET /api/work-items/{id}`.
4. Create only work required by the agreed scope.
5. Record measurable verification criteria and real dependencies before readiness.
6. Use decomposition when separate child items improve verification or delegation.
7. Re-read the item before every existing-item mutation.
8. Use execution and review routes for execution workflow.
9. Report the stored status separately from verification evidence.

## Triage decisions

| Incoming triage role | Cylon action |
|---|---|
| `needs-triage` | Keep unprepared work in backlog until its scope and criteria are clear. |
| `needs-info` | Ask for the missing decision. Record the question with the relevant plan or handoff. An open question alone cannot set `blocked`. |
| `ready-for-agent` or `ready-for-human` | Prepare the same ready item. Select the executor when assigning an execution. |
| `wontfix` | Record the reason for the decision. Use the cancellation route when the lifecycle permits it. |

Backlog and ready describe preparation. Executor selection and recovery decisions have their own records.

## Example assignment and rework

Suppose an agreed plan requires a migration and a later package check.
The coordinator links both items to the plan and makes the package check depend on the migration.
The coordinator starts the migration execution and assigns its ID to the migration implementer.
The implementer verifies ownership before editing.
The implementer records the commit and test evidence in the execution summary.
An independent reviewer inspects that commit and checks every criterion.
If a preservation test fails review, the reviewer records the failed criterion. The item becomes `rejected`.
The coordinator starts a new execution on that item and hands its ID to the implementer.
After the correction, a fresh reviewer checks every criterion against the new commit.
The coordinator verifies `done` and both review records before dispatching the package check.
When resuming between sessions, retrieve the current item and its history before choosing the next eligible assignment.

## Assigned handoffs and execution ownership

Use this workflow for the delegation and review roles in the target repository.
An assigned handoff names the agreed plan ID and revision.
It lists each work item ID, criterion ID and description, and dependency ID.
It names the execution owner, current execution ID, independent reviewer, and expected final stored status.
For fresh work, the delegating coordinator starts an execution before dispatch.
The coordinator reads the item and execution history before sending the handoff.
The coordinator confirms the `inProgress` status and verifies `currentExecutionId` matches the open history ID.
The coordinator includes the assigned delegate and the execution ID in the handoff.
For an existing `inProgress` item, the coordinator reads the item and execution history.
The coordinator verifies the owner from the existing assignment and confirms `currentExecutionId` matches the history ID.
The coordinator passes the owner and ID to the delegate.
Nobody starts a duplicate execution for an existing `inProgress` item.
Read the plan and confirm its status is agreed at the supplied revision.
Read the work item and execution history before implementation.
Confirm the item status is `inProgress` and `currentExecutionId` matches the handoff.
Confirm history contains the same open execution and accurate provider and model values.
Do not begin implementation until these stored checks pass.
Resume only when the handoff still assigns the current execution to you.
Stop and report any owner, item, or execution mismatch.
Do not start another execution to replace an existing current execution.
The handoff names an owner, but API attribution does not prove process identity.
The delegate owns the implementation and completion of the assigned execution.
A fresh independent reviewer owns the review.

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

Create one item:

```sh
curl -i --silent --show-error "$CYLON_URL/api/work-items" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -d '{"planId":"<agreed-plan-guid>","title":"Validate input","description":"Reject invalid input within the agreed plan scope.","kind":"implementation","attribution":{"kind":"agent","label":"copilot"}}'
```

Replace the example `planId` with the agreed plan ID.
For an intentionally unlinked item, omit the field or send `null`.
The API checks the GUID format and rejects empty GUIDs.
Confirm the plan exists and is agreed before linking work.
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
It also includes parent, timestamps, current execution, and attempt count.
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
Read the item and execution history before implementation begins.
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
The delegate completes the assigned execution but does not replace the required independent review.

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
Assign a reviewer who did not implement the work to compare the diff with the plan revision and every criterion.
Caller kind, label, and matching values do not prove independent review.
Read the item, execution history, and review history after each review.
Report `done` only after those reads confirm the valid review and stored item status.
An item rejected after a failed criterion review can start another execution.

Use `/review/failure` for failed or abandoned executions.
Supply `recoveryDecision`, `cause`, and `recommendation`.
`unresolved` and `cancel` decisions also require `recoveryReason`.
Use `/review/decompose` for an atomic failure review and recovery-child creation.
That request also requires `cause`, `recommendation`, `recoveryReason`, `resolutionIsClear`, and complete child specifications.
`retry` moves the item to `ready`.
`unresolved` moves the item to `blocked`.
`cancel` moves the item to `cancelled`.
Decomposition moves the parent to `ready` and adds the new children as prerequisites.
Check the item and review history after recovery.
The coordinator starts each fresh retry or recovery execution before dispatch.
The delegate verifies the assigned execution ID and stored state before editing retry or recovery work.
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
