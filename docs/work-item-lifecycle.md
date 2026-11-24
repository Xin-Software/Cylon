# Work item lifecycle

Work item creation always starts in `Backlog`.
`WorkItem.New(...)` restores stored state and is not the creation operation.

Public status changes express intent:

| Operation | Transition |
|-----------|------------|
| `MarkReady(context)` | `Backlog` → `Ready` |
| `BlockRouting(requestedModel, harness, reason, context)` | `Ready` or `Rejected` → `Blocked` before execution |
| `Unblock(context)` | `Blocked` → `Ready` |
| `Cancel(reason, context)` | Non-terminal items without an execution or pending review → `Cancelled` |

`Cancel` requires a non-empty reason.
Each operation emits a specific event with its actor, time, version, old status, and new status.
The cancel event also records the reason.
Repeated ready or unblocked intents return a no-op without changing the version or time.
`Done` and `Cancelled` reject all mutations.

No public status setter exists.
Execution operations prevalidate aggregate states together before they apply either change.
`StartExecution` sets `InProgress` and records the current execution and attempt number.
Ordinary execution completion sets `AwaitingReview`.
Completion with a confirmed model mismatch sets `Blocked` and retains the completed attempt.
The current execution reference remains present during pending review.
Review operations clear the reference only after they record a review.
Successful reviews approve to `Done` when every criterion passes.
Failed criteria reject to `Rejected`.
Failed and abandoned executions require a cause, recommendation, and recovery decision.
See [work executions](work-executions.md) for the contracts.

`Cancel` and `Unblock` reject items with an active execution or pending review.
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
Every unsafe `/api` request also requires exactly one Origin matching the API scheme, host, and effective port.
Ready, routing block, unblock, and cancel writes require root caller attribution.
They ignore `X-Cylon-Client` and do not require configured actors.
Execution start and completion also require root caller attribution.
They ignore `X-Cylon-Client` and do not look up actors or profiles.
Success, failure, and decomposition reviews also require root caller attribution.
They do not require a reviewer actor or compare caller claims.

| Action | Route |
|---|---|
| Mark ready | `POST /api/work-items/{id}/ready` |
| Record a model routing blocker before execution | `POST /api/work-items/{id}/block-routing` |
| Unblock after recovery | `POST /api/work-items/{id}/unblock` |
| Start or complete an attempt | `POST /api/work-items/{id}/executions` or `.../{executionId}/complete` |
| Review a successful attempt | `POST /api/work-items/{id}/executions/{executionId}/review/success` |
| Recover a failed attempt | `POST /api/work-items/{id}/executions/{executionId}/review/failure` |
| Recover by decomposition | `POST /api/work-items/{id}/executions/{executionId}/review/decompose` |
| Cancel safely | `POST /api/work-items/{id}/cancel` |
| Inspect attempts and reviews | `GET /api/work-items/{id}/executions` and `/reviews` |

Start requires a `Ready` or `Rejected` item and completed dependencies.
Agent starts require provider and model snapshots in the request.
Human starts omit provider and model, or send both as null.
Ordinary completion outcomes require review before another attempt can start.
The user can resolve a completed attempt with a model mismatch by choosing review or a fresh attempt.
Any caller can complete the current attempt with a separate attribution claim.
The execution, item, and attempt must match.
Successful review reaches `Done` only after all criteria pass and every child branch closes.
Failed or abandoned review supports retry, unresolved blocking, safe cancellation, or atomic decomposition.
The API does not provide an execution provider or autonomous worker.

Review claims remain separate from execution start and completion claims.
New reviews leave `reviewerId` and `isSelfReview` null.
Review history preserves historical reviewer IDs and self-review values.
The client label provides no identity or permission.
The API returns actionable ProblemDetails for invalid, stale, and conflicting requests.
See [Local work item HTTP API](local-work-item-api.md) for request bodies, recovery requirements, and errors.

## Work Items UI

Select an item on the Work Items board to open its details.
The panel loads the current item, its version, execution history, and review history.
Its lifecycle section explains the current status.
Execution start and completion send caller attribution.
The current UI sends caller claims for review actions.
The HTTP review routes accept those claims without actor lookup.
Ready, unblock, and cancel actions send caller attribution.
The panel does not create actors or select caller identities.

| Status | Available action |
|---|---|
| Backlog | Mark ready, or cancel with a reason. |
| Ready or Rejected | Start execution, or cancel with a reason. |
| InProgress | Complete the attempt with an outcome and summary. |
| AwaitingReview after success | Select Pass or Fail for every criterion, then record the review. |
| AwaitingReview after failure or abandonment | Record the cause, recommendation, and recovery decision. |
| Blocked after a completed model mismatch | Review this attempt or retry with a fresh attempt. |
| Other Blocked items | Unblock to Ready, or cancel with a reason. |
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

For an ordinary execution failure, record the blocker in the failure review.
Complete that attempt as failed or abandoned.
Choose **Unresolved: block after this execution** in its failure review.
Supply the cause, recommendation, and recovery reason, then record the review.
This review moves the item to Blocked and preserves the completed attempt.
Resolve the blocker, then select **Unblock to ready**.
The routing block endpoint records model selection failures before an attempt starts.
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
