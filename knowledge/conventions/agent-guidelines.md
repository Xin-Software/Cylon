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

[^agents]: AGENTS.md
