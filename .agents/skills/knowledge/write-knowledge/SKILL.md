---
name: write-knowledge
description: "Record durable project knowledge or update concepts when verified rules or source locations change."
---

# Write project knowledge

Record verified, durable supplemental context that future work needs and code cannot readily explain.
Examples include rationale, terminology, nonobvious relationships, constraints, and operational lessons.
Do not restate implementation or record proposals or temporary notes.
Check affected concepts when their sources change.
Correct or deprecate stale claims through new revisions.
Treat current code as authoritative.
Keep plans, work items, and temporary notes in their established locations.
Keep human documentation under `docs/` when the repository uses that convention.

1. Use [retrieve-knowledge](../retrieve-knowledge/SKILL.md) to find any existing concept.
2. Confirm the claim against current sources.
3. State the rule and its scope in concise terms.
4. Cite the sources that support the rule.
5. Preserve related fields and claims that the evidence still supports.
6. Use the [Cylon knowledge API guide](../../cylon/cylon-knowledge/SKILL.md#concept-writes) to save and verify the revision.

Use explicit relationships when the evidence supports a link between concepts.
Share verified changes through the repository's knowledge event workflow.
After commit, check committed hook-generated events against the corresponding source changes.
Never edit historical events.
