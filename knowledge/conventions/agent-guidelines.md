---
type: Guideline
title: Agent guidelines
description: The AGENTS.md rules for agents, which cover ASD-STE100 writing style and four execution principles.
resource: ../../AGENTS.md
tags: [conventions, agents, writing-style]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: agents
    resource: ../../AGENTS.md
    title: AGENTS.md
---

# Writing style

Write all responses in ASD-STE100 Simplified Technical English.[^agents]

* Use the active voice.
* Keep sentences to 20 words or fewer.
* Do not omit parts of the sentence, for example the verb, subject, or article.
* Write one instruction per sentence.
* Write only one topic per paragraph.

# Execution principles

| Principle                  | Summary                                                          |
|----------------------------|------------------------------------------------------------------|
| Think before coding        | State assumptions. Ask when uncertain. Present tradeoffs.        |
| Simplicity first           | Write the minimum code. Add no speculative features or abstractions. |
| Surgical changes           | Touch only what the request needs. Match the existing style. Mention dead code, do not delete it. |
| Goal-driven execution      | Define success criteria as tests or checks. Loop until verified. |

# Implication for this bundle

Write new concepts in this bundle in the same style.
Record observed gaps in [known gaps](/architecture/known-gaps.md). Do not fix them without a request.

# Cylon workflows

The root instructions adopt four portable skills under `.agents/skills/`.
Start with [using-cylon](../../.agents/skills/using-cylon/SKILL.md).
The other skills cover planning, work management, and knowledge.
Cylon holds authoritative implementation plans and work records.
Simple questions do not require records.
Skills must discover the running API contract before requests.
Skills must preserve human agreement boundaries and report unsupported operations.
Copy all four directories together to preserve their relative resources.
The [local testing guide](../../docs/agent-skills.md) explains adoption and isolated testing.

## Engineering skills

The repository also includes adapted engineering skills under `.agents/skills/`.
They supplement the four portable Cylon skills.
They use Cylon for authoritative plans and work records.
The [skill guide](../../docs/agent-skills.md#adapted-engineering-skills) lists their source and dispositions.
Each adapted skill includes the source license.
Copy its linked references and sibling dependencies when adopting it elsewhere.
User-invoked adapted skills retain Codex metadata that disables implicit invocation.

## Delegated work-item lifecycle

Handoffs include the agreed plan ID and revision, work-item IDs, criteria, and dependency IDs.
They name the execution owner, current execution ID, independent reviewer, and expected final stored state.
For fresh work, the coordinator starts an execution, reads the item and execution history, and confirms the `inProgress` status.
The coordinator confirms `currentExecutionId` matches the history ID before dispatch.
The coordinator passes the assigned delegate and the execution ID in the handoff.
For existing `inProgress` work, the coordinator reads the item and execution history.
The coordinator verifies the assigned owner and confirms `currentExecutionId` matches the history ID.
The coordinator passes the owner and the ID to the delegate.
Nobody starts a duplicate execution for an existing `inProgress` item.
The delegate verifies the matching stored execution ID before editing.
The delegate owns execution completion.
A fresh independent reviewer owns the review.
Use [cylon-work-management](../../.agents/skills/cylon-work-management/SKILL.md) for execution and review.
Preserve each known runtime provider or model value.
Send the literal `unknown` separately for each unavailable field.
Never infer concrete metadata from profile defaults or `Auto`.
Unknown metadata does not block tracking or implementation.
Verify the agreed plan revision, stored `inProgress` status, and matching `currentExecutionId` before implementation.
Verify the assigned owner and current execution ID before resuming existing work.
Apply the same execution and metadata requirements before implementing recovery work.
The coordinator starts each fresh retry or recovery execution before dispatch.
Every completion moves the item to `awaitingReview`, not `done`.
Record a review before reporting the item complete.
A successful execution reaches `done` only after all criteria pass and child branches close.
A failed criterion records `rejected`.
Failure recovery records `ready`, `blocked`, or `cancelled` through its supported review decision.
Read the item, execution history, and review history to confirm stored state.
Prose does not replace a required state change.
Mutation requests require caller attribution with kind `agent` or `human`.
These unverified claims do not identify separate processes or authenticate callers.
Caller labels do not prove execution ownership or independent review.

[^agents]: AGENTS.md
