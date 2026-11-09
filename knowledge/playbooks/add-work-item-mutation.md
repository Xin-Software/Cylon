---
type: Playbook
title: Add a work item mutation
description: Steps to add a new Set* operation to WorkItem that follows the aggregate state pattern.
tags: [playbook, domain, work-items]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: mutations
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemMutations.cs
    title: WorkItemMutations.cs
  - id: workitem
    resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
    title: WorkItem.cs
---

# Steps

1. Add the field to `WorkItem.State` when it is new. Add a public read-only property that reads `CurrentState`.
2. Add the field to `WorkItem.New` and pass it to the `State` constructor.
3. Add rules to `StateValidator()` for any valid value.
4. Add rules to `StateValidator(State current)` only when the rule depends on the current state.
5. Add a mutation to `WorkItemMutations`. Copy the shape of `SetTitle`:[^mutations]

   ```csharp
   public static Result<(WorkItem, Event[])> SetPriority(
       this WorkItem workItem, int priority, MutationContext context)
   {
       var contextError = ValidateContext(context, workItem);
       if (contextError is not null)
           return contextError.ToFailureResult<(WorkItem, Event[])>();

       var current = workItem.CurrentState;
       var next = current with { Priority = priority };
       return CommitMutation(workItem, context, next, current.Priority != priority,
           () => new WorkItemPriorityChanged(workItem, context, current.Priority, priority));
   }
   ```

6. Copy input sequences with `.ToArray()`. Do not store the caller's collection.
7. Add tests to `WorkItemMutationTests`. Use `AssertSuccessfulMutation` and `AssertFailedMutation`.
8. Update `NewItem(...)` and `AssertState` in the tests for a new field.
9. Run the tests. See [build and test](/playbooks/build-and-test.md).
10. Update [work item](/domain/work-item.md) and [work item mutations](/domain/work-item-mutations.md) in this bundle.

The `Priority` field is an example only. It does not exist.

# Rules to keep

* Do not change `CurrentState` outside `CommitState`.[^workitem]
* Do not change the version in a mutation. `CommitState` does it. See [work item versioning](/domain/work-item-versioning.md).
* Require `MutationContext` and use `context.Now` for changed timestamps and event occurrence times.
* Reject `Done` and `Cancelled` edits before checking unchanged values or materializing inputs.
* Return copies from public array properties, so callers cannot bypass validation.
* Require a `WorkItemDependencyGraph` for dependency edits, and validate reachable targets before checking for a no-op.
* Return no event and skip `CommitState` when the requested value is unchanged.
* Return the same instance and the events. Do not add events to the sink in the domain.

[^mutations]: WorkItemMutations.cs
[^workitem]: WorkItem.cs
