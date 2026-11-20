---
name: triage
description: "Assess issues or external pull requests, verify claims, and prepare evidence-based recommendations."
disable-model-invocation: true
---

# Triage

Use the requested issue or pull request system for its external records.
Use Cylon for implementation plans and work records.
Do not infer repository labels or change external records without the appropriate authorization.

List items needing attention when asked, with their age and type.
For a selected item, read its description, discussion, labels, and any proposed diff.
Check relevant domain knowledge and decisions against current code.
Search for existing behavior and related prior decisions.
Report where you looked.

Classify the request as a bug or enhancement.
Recommend whether it needs information, is ready for work, needs human action, or should not proceed.
Explain the evidence and uncertainty.
Reproduce reported bugs or verify the proposed change where practical.
Record failed or incomplete reproduction rather than claiming success.
Ask focused questions when essential information is missing.

For a work-ready brief, describe current and desired behavior, interfaces, verifiable criteria, and exclusions.
For a pull request, describe the remaining work rather than treating it as a new implementation.
For rejected enhancements, record durable reasons in the existing knowledge or decision structure when appropriate.
Distinguish a previously implemented request from a rejected request.
Use the repository's Cylon lifecycle for any approved implementation.
