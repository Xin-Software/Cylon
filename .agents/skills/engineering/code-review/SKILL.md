---
name: code-review
description: "Review changes against repository standards and the agreed requirements as separate axes."
---

# Code review

Review the actual change against repository instructions and the originating requirements.
Follow the repository's independent review and delegation rules.
Do not modify code during an independent review.

## Establish scope

Resolve the requested base and inspect the diff and commit list.
Include staged and unstaged changes when the request covers them.
Report an invalid reference or an empty comparison.
Read the agreed Cylon plan and criteria when they apply.
Also read relevant instructions, standards, and existing tests.
If requirements are unavailable, report that limitation rather than assuming them.

## Review two axes

- **Standards:** Check documented repository rules and consistency with surrounding code.
- **Requirements:** Check missing, incorrect, or unrequested behavior against the requirements.

Keep the axes separate so a standards pass cannot conceal a failure to meet requirements.
Use code smells as judgment prompts, not automatic violations.
Consider unclear names, duplication, feature envy, data clumps, primitive obsession, repeated switches, and shotgun surgery.
Also consider divergent change, speculative generality, message chains, middle men, and inappropriate inheritance.
Repository rules take precedence over these heuristics.
Avoid findings that tooling already proves.

Report actionable findings with evidence and file locations.
State missing verification and unresolved risks.
For a delegated Cylon execution, compare every criterion and report PASS or FAIL.
Only the assigned independent reviewer records a delegated execution review.
Use [Cylon work management](../../cylon/cylon-work-management/SKILL.md#start-complete-and-review-an-execution) to record an assigned independent review.
