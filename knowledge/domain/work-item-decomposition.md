---
type: Domain Operation
title: Work item decomposition
description: Atomic domain subtree creation and authoritative hierarchy completion checks.
resource: ../../src/Cylon.Domain/WorkItems/WorkItemDecompositionOperations.cs
tags: [domain, work-items, containment, dependencies, reviews]
sources:
  - id: operations
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemDecompositionOperations.cs
    title: WorkItemDecompositionOperations.cs
  - id: hierarchy
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemHierarchySnapshot.cs
    title: WorkItemHierarchySnapshot.cs
  - id: events
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemEvents.cs
    title: WorkItemEvents.cs
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemDecompositionTests.cs
    title: WorkItemDecompositionTests.cs
  - id: caller-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/CallerWorkItemMutationTests.cs
    title: CallerWorkItemMutationTests.cs
  - id: review-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkReviews/WorkReviewOperationsTests.cs
    title: WorkReviewOperationsTests.cs
---

# Operations

`parent.Decompose(children, hierarchy, context)` returns `Result<(WorkItem, WorkItem[], Event[])>`.
`WorkItemChildSpecification` supplies ID, parent ID, title, description, kind, dependencies, and verification criteria.
The application assigns child IDs before domain validation.
Each proposed child belongs below the target parent, directly or through another proposed child.
Child dependencies can cross branches or trees only within the same plan.
Existing children remain unchanged.
New children start in Backlog with version 1, null execution references, and zero attempts.
Each child inherits the parent's optional plan identity.
The operation updates the parent timestamp and follows the existing loaded-instance version rule.
It preserves the parent's content, status, and explicit prerequisites.
It validates all new states and graphs before it changes the parent.

`WorkItemDecomposed` records parent identity, content, status, and immutable child creation snapshots.
The operation returns that event before the separate child creation events.
All events use the same caller attribution or legacy actor and operation time.[^tests][^caller-tests]

Caller-attributed decomposition records attribution on the parent and child events.[^caller-tests]

# Hierarchy contract

`WorkItemHierarchySnapshot.Create(items, authoritativeItemIds)` returns a validated snapshot.
The item set must exactly match the unique authoritative inventory.
Each parent and prerequisite target must exist in the supplied complete state.
Every parent-child pair and prerequisite edge must use equal plan IDs.
Two null plan IDs match.
The snapshot rejects containment cycles, dependency cycles, and combined completion wait cycles separately.
It copies state and rejects targets whose current state differs, including same-version changes.
The application must load the complete inventory from authoritative storage, never from client child IDs.
Protect the read and subsequent writes within one transaction.
The domain cannot prove that an invented inventory represents the database.

The hierarchy overload of `SetDependencies` validates combined graph integrity before committing proposed prerequisites.
The independent dependency-graph overload remains a reachable prerequisite-only check.

# Completion waits

Successful review requires the snapshot.
Open children prevent parent approval without consuming the pending review.
Done child branches must also contain no open descendants.
Cancelled children close their branches, including for ancestor approval.
Dependencies still require Done targets.

Parents may execute while children remain open.
Parents may use children as prerequisites.
Open children cannot use parents as prerequisites because completion would deadlock.
The combined wait graph follows transitive dependency and containment edges across branches.
It follows Done containment branches but omits their satisfied execution waits.
Cancelled branches provide no closure wait, but the separate dependency-cycle check still includes their edges.

# Guards

Terminal parents reject decomposition.
Active executions and pending reviews reject all content changes and normal decomposition.
`ReviewFailedExecutionAndDecompose` coordinates the pending failure review with direct child creation and explicit parent prerequisites.
It validates the proposed final parent and children together through the same complete hierarchy validator.
It preserves public content and normal decomposition guards.
See [work review](work-review.md) and [failure recovery](../../docs/work-recovery.md).

See [human documentation](../../docs/work-item-decomposition.md) for usage and transaction requirements.

[^caller-tests]: CallerWorkItemMutationTests.cs
[^tests]: WorkItemDecompositionTests.cs
