# Domain (Cylon.Domain)

# Knowledge documents

* [Knowledge domain](../../docs/knowledge-domain.md) - Document identity, metadata, lifecycle, and revision-safe mutations.

# Patterns

* [Aggregate state pattern](aggregate-state-pattern.md) - Aggregates hold an immutable, validated State record and change it only through CommitState.

# Work items

* [Plan](plans.md) - The Plan aggregate, content revision, agreement, and lifecycle.
* [Work item](work-item.md) - The WorkItem aggregate: properties, kinds, and factory.
* [Work item status lifecycle](work-item-status-lifecycle.md) - Allowed status transitions for a work item.
* [Work item mutations](work-item-mutations.md) - Create, field mutation, and status intent operations that return domain events.
* [Work item decomposition](work-item-decomposition.md) - Nested child creation, complete hierarchy snapshots, and parent completion guards.
* [Work item versioning](work-item-versioning.md) - The version increases once per loaded instance.
* [Verification criteria](verification-criteria.md) - Criteria that define how to verify a work item.

# Actors and executions

* [Work actors](work-actors.md) - AgentWorkActor, AgentProfile, and their identifiers.
* [Work execution](work-execution.md) - WorkExecution attempt lifecycle and completion.
* [Work review](work-review.md) - Immutable review records and review operations.
