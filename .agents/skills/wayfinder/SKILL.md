---
name: wayfinder
description: "Map a large uncertain decision space and resolve its available decisions incrementally."
disable-model-invocation: true
---

# Wayfinder

Use this process for work too uncertain or large for one session.
The destination is a decision or agreed implementation plan, not an instruction to implement immediately.
Use [Cylon planning](../cylon-planning/SKILL.md) and [work management](../cylon-work-management/SKILL.md).
Cylon is authoritative for plans and work records.

## Chart the map

1. Define the destination and scope with the user.
2. Survey the decision space breadth-first.
3. Record known decisions, precisely stated open questions, unknown areas, and out-of-scope topics.
4. Create appropriate decision or discovery work items for questions that can be stated clearly.
5. Add only genuine dependency edges after records have identities.
6. Leave unclear questions as unknown areas rather than inventing premature work items.

If the route is already clear and small, use the normal planning workflow instead.
Use the current Cylon contract for all writes and transitions.
Do not treat labels or a local Markdown map as authoritative work state.

## Resolve the frontier

The frontier contains available work whose prerequisites are complete.
Choose an available item and follow the execution lifecycle.
Resolve one question with the appropriate method:

- Research primary sources and report evidence.
- Prototype a specific logic or UI question.
- Discuss design decisions through focused questions and domain modeling.
- Perform a necessary manual task only with the required permissions.

Record the answer and its evidence in the supported Cylon workflow.
Add newly clear questions and real dependencies.
Keep unresolved unknowns distinct from decided or out-of-scope topics.
Follow the required independent review before reporting a work item done.
