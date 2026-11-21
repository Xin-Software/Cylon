# Plans

A plan records a direction, an ordered checklist, agreement, and terminal status.
Its statuses are `Draft`, `Agreed`, `Closed`, and `Abandoned`.
The plan aggregate does not create, load, validate, or change work items.
It does not check whether a referenced plan exists or whether that plan is agreed.
Plans do not store knowledge-document relationships.
The Work Items plan inspector labels `Closed` as `Completed`.
The inspector keeps the `Closed` API and stored status value unchanged.

## Plan lifecycle and revisions

`PlanMutations.Create(title, body, context)` creates a draft plan.
The plan starts at aggregate version 1 and content revision 1.
The body can be empty, but the title cannot be blank.

Content mutations require the current expected content revision.
`SetTitle` and `SetBody` change content revision only when values change.
Checklist additions, text edits, removals, and reordering also change content revision.
Checking and unchecking checklist items changes progress, not content.
An actual toggle advances the aggregate version, updates the timestamp, and emits an audit event.
It preserves the content revision and current agreement fields.
Repeating the current checked state is a no-op that changes no counter, timestamp, or audit history.
Each successful content change updates the timestamp and emits an immutable audit event.
No-op content changes return no events and change no state.
Stale revisions return validation errors before state changes.

The aggregate version differs from the content revision.
The aggregate version follows the loaded-instance rule used by work items.
It increases on the first successful mutation of a loaded plan.
Content revision increases for each content change.
Checklist progress changes do not increase content revision.
Actual checklist progress changes still advance the aggregate version and record an audit event.
Agreement and terminal lifecycle operations do not change content revision.
Persistence must enforce aggregate versions for concurrent lifecycle changes.

## Agreement and terminal states

Human and agent callers can agree to or withdraw agreement without actor registration, activity checks, or identity matching.
Caller contexts use `MutationContext.ForCaller(attribution, time)`.
Agreement records its content revision, caller attribution, and server time.
Legacy contexts retain their actor IDs.
Caller kinds and optional labels remain unverified and grant no permissions.
Agreement records a process decision, not authenticated identity or verified human approval.
Users manage approval decisions outside these record-consistency checks.
Content edits preserve agreement and status.
`Revision > AgreedRevision` marks content that changed after agreement.
Agreeing again records the current content revision.
Agreement without content changes is a no-op.

Withdrawal returns the plan to `Draft` and clears current agreement fields.
The withdrawal event retains the previous legacy actor, revision, and time.
The prior agreement event retains the agreement's caller attribution.
Closing and abandonment work from either nonterminal status.
Neither action requires agreement, checked checklist entries, or completed work items.
Closed and abandoned plans reject every mutation, including no-op requests.

Every plan event derives from `WorkDomainEvent`.
Events record plan identity, caller attribution or legacy actor, aggregate version, and occurrence time.
Mutation events preserve relevant old and new values.
Checklist events return defensive copies of their ordered snapshots.

## Work item plan boundaries

`WorkItem.PlanId` is optional and immutable.
Callers can set it during work item creation or rehydration.
Existing callers can omit it and retain null-plan behavior.
Creation events preserve the plan identity.
Normal and recovery decomposition copy the parent plan identity to every child.

Every dependency edge must connect items with equal plan IDs.
Two null plan IDs match.
Items in different trees can depend on each other when both use the same plan.
Hierarchy snapshots also require each child and parent to use the same plan.
Execution rejects dependency snapshots from another plan.
Graph checks cover every reachable dependency edge.

The domain does not validate plan existence or status.
Planned and unplanned items can exist before a plan is agreed.

## Persistence boundary

Application handlers and the local API persist plans and audit events in SQLite.
Existing-plan writes require a quoted aggregate-version `If-Match` and a JSON `expectedRevision`.
The API does not require configured actors for agreement or withdrawal.
Plan reads expose `agreementAttribution` beside legacy `agreedBy`.
Old agreements without reliable role data expose unknown legacy attribution.
`CreateWorkItemCommand` and `POST /api/work-items` accept an optional nullable GUID `planId`.
Omitting it or sending `null` creates an unlinked item.
A supplied nonempty GUID remains in storage, reads, and creation audits without plan existence or status checks.
Empty or malformed GUIDs fail without creating an item.
The API does not support plan reassignment.
See the [local plan HTTP API](local-plans-api.md) for routes and errors.
