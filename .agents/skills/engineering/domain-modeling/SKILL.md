---
name: domain-modeling
description: "Sharpen domain terminology, test concepts with scenarios, and record durable design decisions."
---

# Domain modeling

Read `knowledge/index.md` and the relevant concepts.
Check their sources against current code before using their claims.
Check relevant decisions in `docs/`.

Challenge terms that conflict with existing domain language.
Propose precise terms for ambiguous concepts.
Test relationships with concrete scenarios and edge cases.
Compare statements about current behavior with the code.
Surface contradictions before recording a decision.

Maintain agent knowledge in `knowledge/` and human documentation in `docs/`.
Use the existing structure instead of creating a separate root glossary.
Update a concept when the task changes its rules.
See [glossary guidance](GLOSSARY-FORMAT.md).

Offer an ADR only when the decision is hard to reverse, surprising without context, and involves real tradeoffs.
Use [ADR guidance](ADR-FORMAT.md) and follow any existing repository convention.
Use [Cylon planning](../../cylon/cylon-planning/SKILL.md) when the decision changes implementation scope.
