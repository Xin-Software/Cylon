---
type: Value Object
title: Verification criteria
description: VerificationCriterion identifies one completion requirement and its verification method.
resource: ../../src/Cylon.Domain/WorkItems/VerificationCriterion.cs
tags: [domain, work-items, verification]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: criteria
    resource: ../../src/Cylon.Domain/WorkItems/VerificationCriterion.cs
    title: VerificationCriterion.cs
---

# Schema

`VerificationCriterion` is a `sealed record` in `VerificationCriterion.cs`.[^criteria]
`VerificationCriterionId` is a readonly record struct containing a `Guid`.
Each criterion requires a nonempty ID. IDs must be unique within one work item.

| Property             | Type                 | Required | Description                                |
|----------------------|----------------------|----------|--------------------------------------------|
| `Id`                 | `VerificationCriterionId` | Yes | Identifies this criterion. |
| `Description`        | `string`             | Yes      | What must be true.                         |
| `VerificationMethod` | `VerificationMethod` | No       | How to verify. Default is 0, which is not a defined value. |
| `VerificationHint`   | `string?`            | No       | Extra guidance for the verifier.           |

# VerificationMethod

| Value         | Number | Meaning (inferred)                          |
|---------------|--------|---------------------------------------------|
| `Manual`      | 10     | A human verifies.                           |
| `Automated`   | 20     | A test or script verifies.                  |
| `AgentReview` | 30     | An AI agent reviews the work.               |

# Notes

* The work item rejects null criteria, empty IDs, and duplicate IDs.
* The work item copies input arrays and returns copies from public collection properties.
* Description and method validation remain outside this task.

[^criteria]: VerificationCriterion.cs
