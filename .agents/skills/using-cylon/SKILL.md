---
name: using-cylon
description: "Use when implementation needs Cylon plans, work records, or repository knowledge. Discover the local API and select a workflow."
---

# Use Cylon

Cylon holds the authoritative implementation plan and work records.
Simple questions do not require a plan or work item.
These skills guide agents; they do not add application capabilities.

## API discovery

1. Read the target repository's instructions.
2. Read the [HTTP protocol](./references/http.md) before any request.
3. Run `cylon status` from the target repository or linked worktree.
4. Report missing tooling or initialization before proceeding.
5. Run `cylon init` only with permission to initialize that repository.
6. Run `cylon start` only when that repository needs its stopped API.
7. Copy the exact address from successful `cylon start` or running `cylon status`.
8. Set `CYLON_URL` to that address without a trailing slash.
9. Fetch `$CYLON_URL/openapi/v1.json` before API requests.
10. Check paths, methods, schemas, and responses against that document.
11. Treat missing operations or incompatible schemas as blockers.
12. Select the workflow below.
13. Report record IDs, verified outcomes, and blocked operations.

The CLI supports only `init`, `start`, `status`, and `stop`.
Its output is human-readable, not JSON.
Do not invent CLI plan, work, knowledge, execution, or review commands.
Do not install packages automatically.

## Select a workflow

| Need | Workflow |
|---|---|
| Record direction, acceptance criteria, or changed scope | [Cylon planning](../cylon-planning/SKILL.md) |
| Create, prepare, decompose, or inspect work | [Cylon work management](../cylon-work-management/SKILL.md) |
| Retrieve evidence or maintain concepts | [Cylon knowledge](../cylon-knowledge/SKILL.md) |

Use the running OpenAPI contract and shared [HTTP protocol](./references/http.md).
The protocol lists current plan, work, execution, review, knowledge, and actor routes.
It distinguishes audited writes from query-only POST requests.

## Delegated implementation handoffs

An assigned handoff names the agreed plan ID and revision.
It lists each work-item ID, criterion ID and description, and dependency ID.
It names the execution owner, current execution ID, independent reviewer, and expected final stored status.
For fresh work, the delegating coordinator starts an execution before dispatch.
The coordinator reads the item and execution history, confirms the `InProgress` status, and matches `currentExecutionId` to the history ID.
The coordinator includes the assigned delegate and the returned execution ID in the handoff.
For an existing `InProgress` item, the coordinator reads the item and execution history.
The coordinator verifies the owner from the existing assignment and confirms `currentExecutionId` matches the history ID.
The coordinator passes the owner and ID to the delegate.
Nobody starts a duplicate execution for an existing `InProgress` item.
The delegate owns the implementation and completion of the assigned execution.
A fresh independent reviewer owns the review.
Read the plan, item, and execution history before implementation.
Confirm the plan remains agreed at the supplied revision.
Confirm the item is `inProgress` and `currentExecutionId` matches the handoff.
Confirm execution history contains the same open execution and accurate provider and model values.
Do not begin implementation until these stored checks pass.
Resume only when the handoff still assigns the current execution to you.
Stop and report any owner, item, or execution mismatch.
Do not start another execution to replace an existing current execution.
Use the same coordinator-start and delegate-check order for retries and recovery work.
Caller attribution and labels do not prove process identity or review independence.
Use [cylon-work-management](../cylon-work-management/SKILL.md) for execution, completion, review, and recovery.

## Caller and approval limits

Audited writes require root caller attribution.
`human` and `agent` describe caller claims, not verified identities or permissions.
`X-Cylon-Client` does not select a caller kind or actor.
Do not provision actors or use browser actor selection.
Actor provisioning and selection routes return `410 actor_api_retired`.
Legacy actor reads remain available.

A user must decide before implementation when the agreed workflow requires that decision.
Agreement records a caller claim and a plan state change.
Agreement does not authenticate a person or verify human approval.
An agent must not submit a human claim when the agent makes the API request.

## Repository and data boundaries

Linked worktrees share the main checkout's database and API.
Never read the secret-bearing API state file for discovery.
Never write that file or access SQLite directly.
Never hard-code a port.
Do not stop an API that another task shares.
Do not mutate a shared API when its OpenAPI contract is incompatible.

Report unavailable tooling, failed discovery, incompatible contracts, and unsupported operations.
Do not silently replace Cylon records with Markdown plans or another task tracker.
Repository documentation can explain decisions without becoming a second authoritative tracker.
Do not claim success when a required Cylon operation remains blocked.
