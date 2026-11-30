# Cylon

Cylon records plans, tracks work from execution through review, and preserves project knowledge.

## Language

### Planning

**Plan**:
A record of the intended outcome, scope, and acceptance checklist.
_Avoid_: Spec

**Acceptance checklist**:
The conditions used to confirm that a Plan meets its intended outcome.

**Checklist progress**:
How many acceptance checklist items are marked complete out of the total.

**Plan content revision**:
A version of the Plan's title, body, and ordered acceptance checklist criteria.
Marking a checklist item complete or incomplete leaves the revision unchanged.

**Plan agreement**:
A recorded decision to proceed with a specific revision of a Plan.

**Outdated plan agreement**:
A recorded agreement that applies to an earlier revision of the plan.

**Plan closure**:
A decision to mark a plan complete.
Cylon allows closure with unchecked acceptance checklist items.

**Plan abandonment**:
A decision to stop pursuing a plan.
Abandonment preserves any recorded plan agreement.

### Work management

**Work item**:
A unit of work with its own scope and verification criteria.
It can stand alone or belong to a Plan.

**Verification criterion**:
A condition that a work item must satisfy, with a method for checking it.

**Decomposition**:
The division of a work item into child work items that contribute to the parent's outcome.

**Dependency**:
A prerequisite work item that must be Done before another work item can start execution.

**Work item difficulty**:
An estimate of the reasoning needed to deliver the whole work item as first understood.
The levels are Low, Medium, High, and Very high.
_Avoid_: Ranking, priority

**Work execution**:
One attempt to carry out a work item.
A retry creates a new execution.

**Work review**:
The assessment of a completed execution.
It records verification results or a recovery decision.

**Work item retrospective**:
An assessment of how a completed work item was defined, planned, executed, and reviewed across all its attempts.
_Avoid_: Retro, process review, execution review

**Retrospective report**:
The record of a work item retrospective's criterion ratings, explanations, and evidence references.

**Recovery decision**:
The choice to retry, decompose, leave the work unresolved, or cancel after a failed or abandoned execution.

**Harness**:
The environment that runs agents and supports delegation to subagents.

**Model**:
The AI model that an agent uses during a work execution.

**Model route**:
The workspace's configured model for one work item difficulty.

**Strict model enforcement**:
A workspace setting that requires confirmation of the selected model before a subagent starts work with a model route.

### Knowledge and attribution

**Cylon project**:
A stable identity for one logical software repository managed by Cylon.

**Knowledge workspace**:
The collection of searchable project knowledge for a registered Git worktree and branch.

**Concept**:
A named record of durable project knowledge, with links to supporting sources where available.

**Authored relationship**:
An explicit assertion from one concept to another.
The concept that makes the assertion owns the relationship.

**Source**:
A repository artifact that supports a claim in a concept.

**Caller attribution**:
The caller's claim that a human or agent performed an action, with an optional label.
Cylon records the claim without verifying identity.
