# Work item lifecycle

Work item creation always starts in `Backlog`.
`WorkItem.New(...)` restores stored state and is not the creation operation.

Public status changes express intent:

| Operation | Transition |
|-----------|------------|
| `MarkReady(context)` | `Backlog` → `Ready` |
| `Block(reason, context)` | Rejects active executions; existing `Blocked` items return a no-op. |
| `Unblock(context)` | `Blocked` → `Ready` |
| `Cancel(reason, context)` | Non-terminal items without an execution or pending review → `Cancelled` |

`Block` and `Cancel` require a non-empty reason.
Each operation emits a specific event with its actor, time, version, old status, and new status.
The block and cancel events also record the reason.
Repeated ready, blocked, or unblocked intents return a no-op without changing the version or time.
`Done` and `Cancelled` reject all mutations.

No public status setter exists.
Execution operations prevalidate aggregate states together before they apply either change.
`StartExecution` sets `InProgress` and records the current execution and attempt number.
`CompleteExecution` sets `AwaitingReview` for every outcome.
The current execution reference remains present during pending review.
Review operations clear the reference only after they record a review.
Successful reviews approve to `Done` when every criterion passes.
Failed criteria reject to `Rejected`.
Failed and abandoned executions require a cause, recommendation, and recovery decision.
See [work executions](work-executions.md) for the contracts.

`Block`, `Cancel`, and `Unblock` reject items with an active execution or pending review.
An item-only change would leave an execution active or discard its required review.
The domain rejects these unsafe intents instead of introducing unrequested cancellation or review operations.
`Blocked` items without an execution can still return to `Ready`.

The internal `TransitionStatus` helper remains available within the domain.
It cannot supply or clear execution metadata.
Review operations record a review before they clear `CurrentExecutionId` and change `AwaitingReview`.

See [work item status lifecycle](../knowledge/domain/work-item-status-lifecycle.md) for all internal transitions.

## HTTP operations

The local API exposes the supported lifecycle operations.
Read the current item before every mutation.
Send its quoted version in `If-Match`.
The API checks that version again inside the transaction.

| Action | Route |
|---|---|
| Mark ready | `POST /api/work-items/{id}/ready` |
| Block or unblock | `POST /api/work-items/{id}/block` or `/unblock` |
| Start or complete an attempt | `POST /api/work-items/{id}/executions` or `.../{executionId}/complete` |
| Review a successful attempt | `POST /api/work-items/{id}/executions/{executionId}/review/success` |
| Recover a failed attempt | `POST /api/work-items/{id}/executions/{executionId}/review/failure` |
| Recover by decomposition | `POST /api/work-items/{id}/executions/{executionId}/review/decompose` |
| Cancel safely | `POST /api/work-items/{id}/cancel` |
| Inspect attempts and reviews | `GET /api/work-items/{id}/executions` and `/reviews` |

Start requires a `Ready` or `Rejected` item, an active executor, and completed dependencies.
Every completion outcome requires review before another attempt can start.
Successful review reaches `Done` only after all criteria pass and every child branch closes.
Failed or abandoned review supports retry, unresolved blocking, safe cancellation, or atomic decomposition.
The API does not provide an execution provider or autonomous worker.

Mutations use the selected actor for `X-Cylon-Client`.
The browser selection must identify an active Human.
The selected actor must be active to start work.
Only the owning executor can complete an attempt.
A deactivated owner can complete an existing attempt.
An active reviewer can review an attempt, including their own.
The client label provides attribution and does not authenticate a caller.
The API returns actionable ProblemDetails for invalid, stale, and conflicting requests.
See [Local work item HTTP API](local-work-item-api.md) for request bodies, recovery requirements, and errors.

## Work Items UI

Select an item on the Work Items board to open its details.
The panel loads the current item, its version, execution history, and review history.
Its lifecycle section explains the current status.
Actions use the configured browser actor.
The panel does not create actors or change the browser selection.

| Status | Available action |
|---|---|
| Backlog | Mark ready, or cancel with a reason. |
| Ready or Rejected | Start execution, or cancel with a reason. |
| InProgress | Complete the attempt with an outcome and summary. |
| AwaitingReview after success | Select Pass or Fail for every criterion, then record the review. |
| AwaitingReview after failure or abandonment | Record the cause, recommendation, and recovery decision. |
| Blocked | Unblock to Ready, or cancel with a reason. |
| Done or Cancelled | Inspect details and history only. |

The successful review closes the item as Done.
There is no separate close action that bypasses review.
A failed criterion returns the item to Rejected.
Parent approval also requires closed child branches.

Failure recovery offers retry, unresolved blocking, cancellation, and recovery children.
Unresolved, cancel, and decompose decisions require a recovery reason.
For decomposition, confirm a clear resolution and add at least one child.
Enter each child's title, description, and kind.
The UI creates direct children without additional child criteria or dependencies.
Use the API for complete child specifications.
The parent receives each recovery child as a prerequisite.
Every prerequisite must reach Done before the parent can restart.

The domain does not support direct blocking of an active attempt.
Complete it as failed or abandoned, then choose unresolved recovery after review.
Do not cancel an active attempt or discard a pending review.

Controls remain disabled while an action runs.
The panel reloads current state and history before it reports success.
Rejected actions show the HTTP status, problem code, and trace ID.
Conflicts and stale versions require an explicit reload.
Timeouts, connection failures, and server failures leave the outcome unknown.
Failed refreshes also require an explicit reload before another action.
Failed actions retain form input.
Check retained input against the reloaded state before submission.
Never repeat an uncertain mutation without reconciliation.

The UI does not run providers or autonomous workers.
Agent execution metadata remains available through the API.
