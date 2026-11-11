---
name: using-cylon
description: "Use when implementation or delegated work needs Cylon plans, work items, executions, reviews, or knowledge. Discover the API and select a workflow."
---

# Use Cylon

Cylon holds the authoritative implementation plan and work records.
Simple questions do not require a plan or work item.
These skills guide agents; they do not add application capabilities.

## API discovery

Get the dynamic loopback address from successful `cylon start` or running `cylon status` output.
Run `cylon start` if `cylon status` reports a stopped API.
Set `CYLON_URL` to that exact address without a trailing slash.
Fetch `$CYLON_URL/openapi/v1.json` and check paths, methods, and schemas against the running API before requests:

```sh
curl --silent --show-error --fail-with-body "$CYLON_URL/openapi/v1.json"
```

Use `$CYLON_URL/scalar` for the interactive reference.
The `$CYLON_URL/openapi` alias also returns OpenAPI JSON.

## Procedure

1. Read the repository instructions.
2. Read the [HTTP protocol](./references/http.md) before any Cylon request.
3. Check `cylon status` from the target repository or linked worktree.
4. Report missing tooling or initialization before proceeding.
5. Run `cylon init` only with permission to initialize that repository.
6. Run `cylon start` when the initialized repository needs its API.
7. Copy the reported loopback address into `CYLON_URL`.
8. Fetch `/openapi/v1.json` from that address.
9. Verify the required paths, methods, schemas, and responses against that running version.
10. Select the workflow below.
11. Report the record IDs, verified outcome, and any blocked operation.

The CLI supports only `init`, `start`, `status`, and `stop`.
Its output is human-readable, not JSON.
Do not invent CLI plan, task, knowledge, or execution commands.
Do not install packages automatically.

| Need | Workflow |
|---|---|
| Record direction, acceptance criteria, or changed scope | [Cylon planning](../cylon-planning/SKILL.md) |
| Create, prepare, decompose, or inspect work | [Cylon work management](../cylon-work-management/SKILL.md) |
| Retrieve evidence or maintain concepts | [Cylon knowledge](../cylon-knowledge/SKILL.md) |

Linked worktrees share the main checkout's database and API.
Never read the secret-bearing API state file for discovery.
Never write that file or access SQLite directly.
Never hard-code a port.
Do not stop the shared API when your task ends.

## Delegated work handoffs

Use [cylon-work-management](../cylon-work-management/SKILL.md) for delegated execution and review.
Give each receiving agent the agreed plan ID and revision.
Give each receiving agent the assigned work-item IDs, criteria, and dependencies.
For continuing work, include the execution owner and current execution ID.
Name the independent review responsibility and the expected final stored state.
Require agents to verify the agreement and item before they start.
Require agents to start execution and verify stored `inProgress` before assigned implementation begins.
For continuing work, require verification of the existing execution owner and matching `currentExecutionId` before resuming.
Require agents to preserve each known runtime provider or model value.
Require agents to send the literal `unknown` separately for each unavailable field.
Never infer a concrete value from `Auto` or profile defaults.
Unknown metadata does not block tracking or implementation.
Require agents to record supported execution and review transitions through the API.
Require agents to read stored items and histories before reporting completion.
Prose does not replace a required Cylon state change.
Agent requests can resolve to the same configured actor.
Do not claim separate reviewer attribution from separate agent processes.

## Stop conditions

Report unavailable tooling, failed discovery, incompatible contracts, and unsupported operations explicitly.
Do not silently replace Cylon records with Markdown plans or another task tracker.
Repository documentation can explain decisions without becoming a second authoritative work tracker.
Do not claim success when a required Cylon operation remains blocked.
