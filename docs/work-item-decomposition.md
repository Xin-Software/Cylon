# Work item decomposition

Decomposition creates a nested subtree below an existing work item.
It keeps containment separate from execution prerequisites.
Dependencies may connect different branches or trees within one plan.

## Domain contracts

```csharp
var hierarchy = WorkItemHierarchySnapshot.Create(allItems, authoritativeItemIds).ToValueOrThrow();
var result = parent.Decompose(childSpecifications, hierarchy, context);
```

Import `Cylon.Domain.WorkItems` for these types and operations.
`Decompose` returns `Result<(WorkItem, WorkItem[], Event[])>`.
Each flat `WorkItemChildSpecification` contains these fields:

```csharp
new WorkItemChildSpecification(id, parentId, title, description, kind, dependencies, verificationCriteria);
```

The application assigns new child IDs.
Each child identifies either the target parent or another proposed child as its parent.
Specifications can reference other proposed children as prerequisites.
The operation rejects existing IDs, duplicate IDs, missing parents, and children outside the proposed subtree.
It validates every child before it changes the parent.

Each new child starts in `Backlog`, with version 1 and the supplied creation time.
Its current execution is null, and its attempt count is zero.
Each child inherits the parent's optional plan identity.
Decomposition preserves the parent's status, content, and prerequisites.
It updates the parent's timestamp and uses the existing loaded-instance version rule.
It emits `WorkItemDecomposed`, then one `WorkItemCreated` event for each child.
The parent event contains immutable child creation snapshots, including parent links, content, and prerequisites.
Each child creation snapshot includes the inherited plan identity.
Every event records the same actor and time.
Failed decomposition returns no aggregates or events and changes no existing state.

Terminal parents reject decomposition.
Parents can execute even when they have open children.
All content changes reject active executions and pending reviews, including unchanged values.
Normal decomposition also rejects those states.
Failure reviews use the separate [atomic recovery operation](work-recovery.md).
That operation coordinates review, child creation, and explicit recovery prerequisites without weakening these public guards.

## Complete hierarchy input

The snapshot requires the full authoritative item inventory and every corresponding item exactly once.
Each item must contain its complete stored parent, status, and dependency data.
Every child and parent must share a plan identity.
Every prerequisite edge must connect items with the same plan identity.
Two null plan IDs match.
The snapshot rejects missing inventory items, extra items, duplicate IDs, and missing parent or dependency targets.
It rejects containment cycles, dependency cycles, and combined completion deadlocks.
It copies aggregate state and collection values.
Operations reject a target whose state no longer matches the snapshot.
The comparison checks content and execution state, not only version.

The application must load the inventory and items from protected authoritative storage.
It must never derive the inventory from a client-supplied child list.
The domain cannot discover a deliberately false inventory or concurrent database changes.
Protect hierarchy reads, validation, aggregate writes, and audit writes within one transaction.
Reload and validate after conflicts.

## Parent approval and dependencies

```csharp
item.ReviewSuccessfulExecution(execution, reviewer, criterionResults, hierarchy, context);
parent.SetDependencies(childPrerequisites, hierarchy, context);
```

Successful review requires the authoritative hierarchy even when the item has no children.
An open child prevents approval and leaves the pending review unchanged.
Done children permit approval only when their descendant branches also contain no open children.
A cancelled child closes its branch, so its descendants do not prevent ancestor approval.
A failed criterion can still reject a parent with open children.

Containment requires child closure before parent completion.
Execution prerequisites require `Done`, not merely closure.
A parent may depend on its child.
An open child cannot depend on its parent because their completion waits form a deadlock.
The combined check follows transitive prerequisites and containment across branches.
It follows Done containment branches to detect inconsistent open descendants.
It exempts cancelled containment branches without treating cancellation as dependency success.
The separate dependency-cycle check still includes terminal items.

The hierarchy overload of `SetDependencies` checks complete graph integrity before it changes an item.
The older `WorkItemDependencyGraph` overload checks reachable prerequisite cycles only.
Hierarchy-aware storage must validate every persisted creation or dependency change.
