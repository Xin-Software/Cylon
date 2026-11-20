---
name: handoff
description: Summarize the current work so a fresh agent can continue it.
argument-hint: "What will the next session do?"
disable-model-invocation: true
---

# Prepare a handoff

Use the user's stated purpose to choose what the next agent needs.
Summarize the outcome, current state, verification evidence, blockers, and next action.
Reference existing decisions, source files, commits, and artifacts by path or URL.
List the skills the next agent should read.

For an active Cylon assignment, use [Cylon work management](../../cylon/cylon-work-management/SKILL.md#assigned-handoffs-and-execution-ownership).
Include the record IDs, agreed revision, criteria, dependencies, execution owner, execution ID, and review status when they apply.
A handoff describes stored state. Use the supported workflow to change it.

Remove secrets and unnecessary personal information.
Save the file in the user's temporary directory and report its path.
