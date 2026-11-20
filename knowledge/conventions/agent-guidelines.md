---
type: Guideline
title: Agent guidelines
description: Repository agent rules for communication, skill selection, implementation, and independent review.
resource: ../../AGENTS.md
tags: [conventions, agents, writing-style]
sources:
  - id: agents
    resource: ../../AGENTS.md
    title: AGENTS.md
  - id: skills
    resource: ../../docs/agent-skills.md
    title: Agent skill guide
  - id: execution
    resource: ../../.agents/skills/cylon/cylon-work-management/SKILL.md
    title: Cylon work management
---

# Repository rules

[AGENTS.md](../../AGENTS.md) defines communication, knowledge use, implementation, and independent review.
Use Simplified Technical English in new concepts.
Check each relevant concept against its current sources.
Record observed gaps in [known gaps](/architecture/known-gaps.md).

# Cylon workflows

Start with [using-cylon](../../.agents/skills/cylon/using-cylon/SKILL.md) when work needs Cylon records or knowledge retrieval.
Cylon holds authoritative implementation plans and work items.
Simple questions need no records.
The [skill guide](../../docs/agent-skills.md) lists the engineering and productivity skills and explains discovery and testing.

## Delegated execution

Use [Cylon work management](../../.agents/skills/cylon/cylon-work-management/SKILL.md#assigned-handoffs-and-execution-ownership) for handoffs, execution ownership, and reviews.
Verify the stored result before reporting completion.
