# General

Write all responses in ASD-STE100 simplified technical english.

Rules:
 - Use the active voice.
 - Keep sentences to 20 words or fewer.
 - Do not omit parts of the sentence (e.g. verb, subject, article) to make the text shorter.
 - Write one instruction per sentence.
 - Write only one topic per paragraph.


# Knowledge

Read `knowledge/index.md` before work on this repository.
Read the concepts that apply to the task.
Check their sources against the current code before using their claims.
Update affected concepts when your changes alter their rules or code locations.
Keep agent knowledge in `knowledge/` and human documentation in `docs/`.

# Cylon workflows

Use `.agents/skills/using-cylon/SKILL.md` when implementation needs plans, work records, or knowledge retrieval.
Cylon holds the authoritative implementation plan and work records.
Simple questions do not require Cylon records.
Follow the selected skill's API discovery, human agreement, and failure rules.
See `docs/agent-skills.md` for local testing and copying.


# Delegation

For small, isolated implementation tasks, the primary agent may undertake the implementation directly.

For all other implementation tasks:

**Separate planning, implementation, and review. Always use isolated agents and worktrees.**

## Coordination

The primary agent acts as the coordinator.

- Discuss requirements and agree on a plan before implementation.
- Define clear, verifiable success criteria.
- Record agreed plans and their criteria.
- Delegate implementation to a subagent with a fresh context.
- Provide only the approved plan and necessary context.
- Do not implement code directly.

## Implementation

**Every implementation agent must use its own Git worktree and branch.**

- Create or assign a dedicated worktree before making changes.
- Never modify the coordinator's working tree.
- Follow the approved plan and repository instructions.
- Make minimal changes and run relevant tests.
- Delegate an independent review to a fresh subagent.

## Review

**Every implementation must pass independent review.**

- Review the actual changes against the original success criteria.
- Check correctness, completeness, and test results.
- Do not modify code during review.
- Report PASS or FAIL with concise findings.
- On failure, the implementer must correct the issues and request another fresh review.
- Repeat until the review passes or progress becomes blocked.

## Completion

- Report only the final status, change summary, and verification results to the coordinator.
- Report blockers when the agent cannot make progress.
- Integrate changes only after a successful review.
- Remove temporary worktrees after integration.

## Harness Independence

Use the available delegation tools without assuming a specific agent harness.
If nested delegation is unavailable, the coordinator must arrange the independent review.
Never substitute self-review for independent verification.

# Implementation

## 1. Think Before Coding

**Don't assume. Don't hide confusion. Surface tradeoffs.**

Before implementing:
- State your assumptions explicitly. If uncertain, ask.
- If multiple interpretations exist, present them - don't pick silently.
- If a simpler approach exists, say so. Push back when warranted.
- If something is unclear, stop. Name what's confusing. Ask.

## 2. Simplicity First

**Minimum code that solves the problem. Nothing speculative.**

- No features beyond what was asked.
- No abstractions for single-use code.
- No "flexibility" or "configurability" that wasn't requested.
- No error handling for impossible scenarios.
- If you write 200 lines and it could be 50, rewrite it.

Ask yourself: "Would a senior engineer say this is overcomplicated?" If yes, simplify.

## 3. Surgical Changes

**Touch only what you must. Clean up only your own mess.**

When editing existing code:
- Don't "improve" adjacent code, comments, or formatting.
- Don't refactor things that aren't broken.
- Match existing style, even if you'd do it differently.
- If you notice unrelated dead code, mention it - don't delete it.

When your changes create orphans:
- Remove imports/variables/functions that YOUR changes made unused.
- Don't remove pre-existing dead code unless asked.

The test: Every changed line should trace directly to the user's request.

## 4. Goal-Driven Execution

**Define success criteria. Loop until verified.**

Transform tasks into verifiable goals:
- "Add validation" → "Write tests for invalid inputs, then make them pass"
- "Fix the bug" → "Write a test that reproduces it, then make it pass"
- "Refactor X" → "Ensure tests pass before and after"

For multi-step tasks, state a brief plan:
```
1. [Step] → verify: [check]
2. [Step] → verify: [check]
3. [Step] → verify: [check]
```

Strong success criteria let you loop independently. Weak criteria ("make it work") require constant clarification.