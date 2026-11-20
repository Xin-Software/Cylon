---
name: to-tickets
description: "Break an agreed plan into verifiable vertical slices and real dependency edges."
disable-model-invocation: true
---

# Decompose work

Read the agreed Cylon plan and relevant source evidence.
Use [Cylon work management](../cylon-work-management/SKILL.md) for work records and transitions.
Draft small, independently verifiable vertical slices that deliver behavior across the necessary layers.
Describe the outcome, acceptance criteria, and genuine prerequisites for each slice.
Leave work without prerequisites independent.
Propose preparatory refactoring only when it is needed.
Present the breakdown for agreement when the workflow requires it.

For a wide mechanical refactor, consider expand, migrate in bounded batches, then contract.
Make migration batches depend on the expansion.
Make contraction depend on every migration batch.
If batches cannot remain independently green, explicitly identify the integration verification.
Record approved criteria and dependencies through the supported API.
Do not substitute tracker labels or local Markdown tickets for Cylon work records.
