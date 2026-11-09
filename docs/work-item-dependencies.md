# Work item dependencies

Dependencies identify prerequisites. `ParentId` identifies containment.
Every dependency edge requires equal `PlanId` values.
Two null plan IDs match, and items in different trees can share dependencies within one plan.
Planned and unplanned items cannot depend on each other.
The independent dependency graph checks prerequisite links only.
The complete hierarchy snapshot also checks containment and combined completion waits.
Items can reference other branches and trees.
Containment also requires each child and parent to use the same plan.

## Mutation contracts

`VerificationCriterion` replaces `VerificationCriteria`.
Each criterion requires a nonempty `VerificationCriterionId`.
Criterion IDs must be unique within the work item.
Each criterion requires a nonblank description and a defined verification method.

`Create` and `SetDependencies` require a `WorkItemDependencyGraph` immediately before their `MutationContext` argument.
`Create` also accepts an optional final `PlanId` after the context.
Construct the graph with `new WorkItemDependencyGraph(workItems)`.
The constructor copies the supplied items' dependency arrays and plan identities.
The supplied items must have distinct IDs.
Pass `new WorkItemDependencyGraph([])` when the proposed dependency list is empty.
There is no optional graph argument or permissive null fallback.
`WorkItemDependencyGraph.Validate(targetId, proposedDependencies)` also exposes the reachable graph check.
An overload accepts the target `PlanId` when the target is not in the snapshot.
The aggregate separately enforces nonempty, unique IDs and rejects direct self-dependencies.

The application must supply every dependency target reachable through the proposed links.
Each supplied item must contain its complete stored dependency list.
This includes targets in other trees.
The domain cannot detect omitted edges when a supplied item's dependency list is incorrect.
Missing reachable targets produce validation errors.

Validation replaces the target item's old edges with the proposed edges.
It checks every reachable node and dependency edge, not only paths returning to the target.
The plan identity must match on every edge.
Cycle errors include the cycle's work item IDs.
Diamonds are valid because completed nodes can have multiple incoming links.
Unreachable cyclic or incomplete components do not prevent the change.
The application does not need to supply the target item; the mutation already has its proposed state.

Dependency IDs must be nonempty and unique.
An item cannot depend on itself.
`Done` and `Cancelled` items reject every edit, including no-ops.
Other dependency no-ops still require a valid reachable graph.
All content edits reject active executions and pending reviews, including no-op dependency calls.
Failed mutations change no state and return no item or events.
Public aggregate collection properties return copies, so callers cannot bypass validation by changing an array.

`WorkItem.New` rehydrates stored state and checks local invariants.
Its optional final `planId` argument restores immutable plan identity.
It does not validate the graph because loading one item does not supply other items.
Do not use rehydration to create new items or persist unvalidated dependency changes.

The hierarchy overload accepts `SetDependencies(dependencies, hierarchy, context)`.
It checks the full authoritative inventory, same-plan containment and prerequisites, and combined completion deadlocks.
Parents may depend on children, but open children cannot depend on parents.
Execution requires each supplied completed prerequisite to share the item's plan identity.
See [work item decomposition](work-item-decomposition.md) for the complete-input contract and cancelled-child rules.

## Concurrent graph integrity

The domain validates a snapshot. It cannot ensure serializable graph updates.
Two writers can independently validate `A -> B` and `B -> A`, then jointly create a cycle.
Optimistic version checks on separate target items do not prevent this write skew.

The application and storage layer must protect graph reads, target existence, validation, and writes as one operation.
Use effective serializable transactions or equivalent graph-wide coordination.
The protection must also cover target deletion and concurrent dependency changes.
Retry conflicts by loading a fresh graph and validating again.
Persist aggregate changes and their audit events together.
These domain APIs do not implement or guarantee that transaction protection.
