# Communication

Write in ASD-STE100 Simplified Technical English.
Use the active voice.
Keep sentences to 20 words or fewer.
Use complete sentences.
Write one instruction per sentence.
Write one topic per paragraph.

# Repository knowledge

Keep human documentation in `docs/`.

# Skills and Cylon records

Use [using-cylon](.agents/skills/cylon/using-cylon/SKILL.md) when a task needs Cylon plans, work items, or knowledge retrieval.
Cylon holds the authoritative implementation plans and work items.
Answer simple questions directly.
Follow the Cylon skills for API discovery, record operations, and failure handling.

Choose an engineering skill for design, implementation, diagnosis, verification, or review.
Choose a productivity skill for communication, decisions, handoffs, learning, or agent guidance.
See the [skill guide](docs/agent-skills.md) for skill installation, common workflows, and setup conflict resolution.

# Plan and implement

State the objective, assumptions, and observable success criteria before implementation.
Ask the user to resolve uncertainty that changes the scope or expected behavior.
For multi-step work, pair each step with a verification check.
Use the simplest change that meets the agreed criteria.
Match the existing style and preserve behavior outside the requested scope.
Remove code made unused by your change.
Report unrelated dead code separately.
Run the relevant checks and report any verification gaps.

# Delegate and review

The primary agent can implement small, isolated changes directly.
Use a dedicated Git branch and worktree for each implementation agent.
Arrange independent review for every implementation.

For other implementation work, the primary agent coordinates planning, implementation, and review.

1. Agree the plan and acceptance checklist with the user before implementation.
2. Record the agreed plan and work items in Cylon.
3. Assign a fresh implementation agent a dedicated Git branch and worktree.
4. Use [Cylon work management](.agents/skills/cylon/cylon-work-management/SKILL.md#start-complete-and-review-an-execution) to record and verify the assigned execution.
5. Give the implementer the agreed scope and the context needed for the assignment.
6. Ask a fresh reviewer to inspect the actual changes and verification evidence.
7. Integrate the changes after the review passes.
8. Remove the temporary worktree after integration.

The implementer makes focused changes, runs checks, and reports results or blockers to the coordinator.
The reviewer uses [code-review](.agents/skills/engineering/code-review/SKILL.md) and reports PASS or FAIL without editing the changes.
On FAIL, the implementer corrects the findings and a fresh reviewer repeats the review.
If the implementer cannot dispatch a reviewer, the coordinator arranges one.

<!-- cylon:begin -->
## Cylon records

Use [using-cylon](.agents/skills/cylon/using-cylon/SKILL.md) to discover this repository's API.
Read plans and record agreement with [cylon-planning](.agents/skills/cylon/cylon-planning/SKILL.md).
Use [cylon-work-management](.agents/skills/cylon/cylon-work-management/SKILL.md) to read and update work items, executions, and reviews.
Use [retrieve-knowledge](.agents/skills/knowledge/retrieve-knowledge/SKILL.md) before planning, diagnosis, code changes, and review.
Simple file lookups do not require a search.
Treat current code as authoritative for implemented behaviour.
Check stored claims against their sources.
Never change code solely to match stored knowledge.
Use [write-knowledge](.agents/skills/knowledge/write-knowledge/SKILL.md) to correct stale concepts and source references.
Record only verified, durable context that code does not readily explain.
Include generated knowledge-events/ changes with the corresponding source changes.
Verify the committed events against those changes after commit.
Use [knowledge-review](.agents/skills/knowledge/knowledge-review/SKILL.md) for a requested review of stored concepts.

Select engineering and productivity skills by their declared purpose and invocation policy.
Use [what-next](.agents/skills/engineering/what-next/SKILL.md) to choose a workflow.
Use [to-plan](.agents/skills/engineering/to-plan/SKILL.md) and [to-work-items](.agents/skills/engineering/to-work-items/SKILL.md) to prepare work.
Use [implement](.agents/skills/engineering/implement/SKILL.md) for scoped work and [implement-plan](.agents/skills/engineering/implement-plan/SKILL.md) for a whole plan.
<!-- cylon:end -->
