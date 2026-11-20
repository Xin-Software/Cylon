---
name: improve-codebase-architecture
description: Scan a codebase for deepening opportunities, present them as a visual HTML report, then grill through whichever one you pick.
disable-model-invocation: true
---

# Improve Codebase Architecture

Surface architectural friction and propose **deepening opportunities**: refactors that turn shallow modules into deep ones. The aim is testability and AI-navigability.

This command is _informed_ by the project's domain model and built on a shared design vocabulary:

- Read [codebase-design](../codebase-design/SKILL.md) for the architecture vocabulary and principles.
- Use the project's existing domain knowledge and decisions to name seams and avoid re-litigating decisions.
- In Cylon, use the [Cylon knowledge skill](../../cylon/cylon-knowledge/SKILL.md) and check cited sources against current code.

## Process

### 1. Explore

**Scope before you scan: YAGNI.** Deepening a module pays off by making future changes to it easier, so put extra weight on the parts of the codebase that have recently changed. Decide *where* to look before you look:

- If the user named a direction (a module, a subsystem, a pain point), take it, and skip the inference below.
- Otherwise, walk back a good stretch of the commit history (`git log --oneline`) to find the codebase's hot spots, the files and areas that keep coming up, and let those paths pull your attention first. If the changes are scattered with no clear hot spot, widen the net.

Read the relevant domain knowledge and decisions in the area first.

Explore the codebase within the repository's delegation rules.
Do not follow rigid heuristics; note where you experience friction:

- Where does understanding one concept require bouncing between many small modules?
- Where are modules **shallow**, with an interface nearly as complex as the implementation?
- Where have pure functions been extracted just for testability, but the real bugs hide in how they're called (no **locality**)?
- Where do tightly-coupled modules leak across their seams?
- Which parts of the codebase are untested, or hard to test through their current interface?

Apply the **deletion test** to suspected shallow modules.
If deleting a module removes no meaningful complexity, it may be a pass-through.
If its complexity spreads to callers, it may provide useful locality.

### 2. Present candidates as an HTML report

Write a self-contained HTML report in a location permitted by the current environment and user.
Give the user its path and open it only when the environment permits.

Use local CSS and inline SVG for diagrams so the report works without network access.
Escape untrusted content before inserting it into HTML.
Each candidate gets a **before/after visualisation**.

For each candidate, render a card with:

- **Files**: which files/modules are involved
- **Problem**: why the current architecture is causing friction
- **Solution**: plain English description of what would change
- **Benefits**: explained in terms of locality and leverage, and how tests would improve
- **Before / After diagram**: side-by-side, custom-drawn, illustrating the shallowness and the deepening
- **Recommendation strength**: one of `Strong`, `Worth exploring`, `Speculative`, rendered as a badge

End the report with a **Top recommendation** section: which candidate you'd tackle first and why.

Use existing domain vocabulary and the [codebase-design](../codebase-design/SKILL.md) vocabulary.

**ADR conflicts**: if a candidate contradicts an existing ADR, only surface it when the friction is real enough to warrant revisiting the ADR. Mark it clearly in the card (e.g. a warning callout: _"contradicts ADR-0007, but worth reopening because…"_). Don't list every theoretical refactor an ADR forbids.

See [HTML-REPORT.md](HTML-REPORT.md) for the report structure, diagram patterns, and styling guidance.

Do NOT propose interfaces yet. After the file is written, ask the user: "Which of these would you like to explore?"

### 3. Grilling loop

Once the user picks a candidate, use [grilling](../../productivity/grilling/SKILL.md) to discuss constraints, dependencies, boundaries, and tests.
Ask focused questions and resolve dependencies between decisions.

Use [Cylon planning](../../cylon/cylon-planning/SKILL.md) when the user requests implementation.

Use [domain-modeling](../domain-modeling/SKILL.md) to maintain the domain model as decisions crystallize:

- **Naming a module after a new concept?** Record the term in the existing knowledge structure when appropriate.
- **Sharpening a fuzzy term?** Update the relevant concept when the user agrees.
- **User rejects the candidate with a load-bearing reason?** Offer an ADR, framed as: _"Want me to record this as an ADR so future architecture reviews don't re-suggest it?"_ Only offer when the reason would actually be needed by a future explorer to avoid re-suggesting the same thing; skip ephemeral reasons ("not worth it right now") and self-evident ones.
- **Want alternative interfaces?** Use the [design-it-twice](../codebase-design/DESIGN-IT-TWICE.md) process.
