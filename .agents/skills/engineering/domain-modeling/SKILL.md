---
name: domain-modeling
description: "Sharpen domain terminology, test concepts with scenarios, and record durable design decisions."
---

# Domain modeling

Read relevant concepts through the [Cylon knowledge skill](../../cylon/cylon-knowledge/SKILL.md).
Check their sources against current code before using their claims.
Read existing glossary maps and decisions for the affected domain context.
Check relevant human decisions in `docs/`.

Challenge terms that conflict with existing domain language.
Propose precise terms for ambiguous concepts.
Test relationships with concrete scenarios and edge cases.
Compare statements about current behavior with the code.
Surface contradictions before recording a decision.

Maintain agent knowledge in the Cylon knowledge store and human documentation in `docs/`.
Use existing concept references instead of creating a separate root glossary.
Update the concept when its rules or source locations change.
Cite the current implementation, tests, or decision document that supports each changed rule.
See [glossary guidance](GLOSSARY-FORMAT.md).

Offer an ADR only when the decision is hard to reverse, surprising without context, and involves real tradeoffs.
Use [ADR guidance](ADR-FORMAT.md) and follow any existing repository convention.
Use [Cylon planning](../../cylon/cylon-planning/SKILL.md) when the decision changes implementation scope.
