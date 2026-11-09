---
type: Reference
title: Known gaps
description: Incomplete parts, missing registrations, and naming mismatches found in the code on 2026-11-09.
tags: [architecture, gaps, technical-debt]
generated: { by: copilot-sdk/assistant, at: 2026-11-09T00:08:36Z }
stale_after: 2027-02-08T00:00:00Z
---

# Missing implementations

| Gap                                                       | Concept                                         |
|-----------------------------------------------------------|-------------------------------------------------|
| `Cylon.Application.Contracts` contains only a template `Class1`. | [Solution layout](/architecture/solution-layout.md) |
| `WorkExecution` has no types.                             | [Work execution](/domain/work-execution.md)     |
| `AgentWorkActor` has no factory, constructor, or `CommitState`. | [Work actors](/domain/work-actors.md)     |

# Possible defects

| Observation                                               | Concept                                         |
|-----------------------------------------------------------|-------------------------------------------------|
| `AddApplicationFrameworkServices()` does not register `IAfterCommitActions`. The middleware needs it. | [After-commit actions](/framework/after-commit-actions.md) |
| `AgentProfile.Id` and `AgentWorkActor.Id` are never set.  | [Work actors](/domain/work-actors.md)           |
| `VerificationCriteria.VerificationMethod` defaults to 0, which is not a defined value. | [Verification criteria](/domain/verification-criteria.md) |

# Naming mismatches

| File                       | Type inside                |
|----------------------------|----------------------------|
| `IAggregateStore.cs`       | `IStore<T, TId>`           |
| `AcceptanceCriteria.cs`    | `VerificationCriteria`     |
| `WorkActor.cs`             | `WorkActorId` only         |

# Unused code

* `EventHandlerExtensions` is an empty static class.
* [Decision](/results/decision.md) has no callers in `src/`.
* Several central package versions have no references. See [package management](/architecture/package-management.md).
