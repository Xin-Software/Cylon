---
name: implement-plan
description: "Implement an agreed Cylon plan and its work items on one integration branch."
disable-model-invocation: true
---

Use [Cylon planning](../../cylon/cylon-planning/SKILL.md) to read the plan, agreement, and checklist.
Check that the plan status is `agreed` and its agreement matches the current revision.
Use [Cylon work management](../../cylon/cylon-work-management/SKILL.md) to read linked items, dependencies, and execution history.
If work items are missing, direct the user to [to-work-items](../to-work-items/SKILL.md).

1. Read the dependency graph. Identify all ready items whose dependencies are done.
2. Create an integration branch for the plan.
3. [Confirm difficulty](../../cylon/cylon-work-management/SKILL.md#confirm-difficulty-before-delegation) before delegation.
   [Resolve the model route](../../cylon/cylon-work-management/SKILL.md#resolve-the-model-route-at-handoff) for the confirmed work item.
4. Prepare a dedicated branch and worktree for each eligible item. Use the integration branch as the base.
5. [Dispatch the implementer](../../cylon/cylon-work-management/SKILL.md#dispatch-the-implementer).
   Pass the record IDs, criteria, and evidence pointers. Run independent items in parallel where possible.
6. Have implementers use [TDD](../tdd/SKILL.md), bring in the latest integration changes, and rerun relevant checks. Record each completed attempt with its commit and evidence.
   Follow [model mismatch completion](../../cylon/cylon-work-management/SKILL.md#complete-and-recover-a-model-mismatch) when the harness confirms a mismatch after dispatch.
7. Review each attempt in Awaiting Review using [code review](../code-review/SKILL.md).
   Wait for the user’s decision when a model mismatch blocks an attempt.
   Record each review result through the API.
8. Integrate reviewed commits. Refresh the ready items as dependencies complete. Repeat from step 3 for each new handoff. Retry rejected work after addressing findings. Report any blockers that prevent completion.
9. Review the integration diff against the plan and run its final checks. Record checklist progress after verification.
10. Close the plan when its work and checklist are complete. Report the integration branch and remove temporary worktrees.
