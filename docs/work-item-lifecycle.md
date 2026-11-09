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
Task 8 must record a review before it clears `CurrentExecutionId` and changes `AwaitingReview`.

See [work item status lifecycle](../knowledge/domain/work-item-status-lifecycle.md) for all internal transitions.
