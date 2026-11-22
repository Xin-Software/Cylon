---
name: using-cylon
description: "Discover the local Cylon API when a task needs plans, work items, execution history, or stored knowledge."
---

# Use Cylon

Cylon holds the authoritative implementation plans and work items.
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

The CLI manages the local installation and API with `init`, `start`, `status`, and `stop`.
Use `cylon work list` for a read-only work summary when the installed CLI supports it.
Read the CLI address output as text.
Use the HTTP API for the workflows below.
Do not install packages automatically.

## Select a workflow

| Need | Workflow |
|---|---|
| Record direction, acceptance criteria, or changed scope | [Cylon planning](../cylon-planning/SKILL.md) |
| Create, prepare, execute, review, or inspect work items | [Cylon work management](../cylon-work-management/SKILL.md) |
| Retrieve evidence or maintain concepts | [Cylon knowledge](../cylon-knowledge/SKILL.md) |

Use the running OpenAPI contract and shared [HTTP protocol](./references/http.md).
It distinguishes audited writes from query-only POST requests.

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

Linked worktrees share the API and the database for plans and work items.
Knowledge uses a branch-bound workspace database.
Use the workspace selection steps in the HTTP protocol for knowledge requests.
Never read the secret-bearing API state file for discovery.
Never write that file or access SQLite directly.
Never hard-code a port.
Do not stop an API that another task shares.
Do not mutate a shared API when its OpenAPI contract is incompatible.

Report unavailable tooling, failed discovery, incompatible contracts, and unsupported operations.
Do not silently replace Cylon records with Markdown plans or another task tracker.
Repository documentation can explain decisions without becoming a second authoritative tracker.
Do not claim success when a required Cylon operation remains blocked.
