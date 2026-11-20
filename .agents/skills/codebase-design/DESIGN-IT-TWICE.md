# Design It Twice

When the user wants to explore alternative interfaces for a chosen deepening candidate, compare distinct designs. Based on "Design It Twice" (Ousterhout): your first idea is unlikely to be the best.

Uses the vocabulary in [SKILL.md](SKILL.md): **module**, **interface**, **seam**, **adapter**, **leverage**.

## Process

### 1. Frame the problem space

Write a user-facing explanation of the problem space for the chosen candidate:

- The constraints any new interface would need to satisfy
- The dependencies it would rely on, and which category they fall into (see [DEEPENING.md](DEEPENING.md))
- A rough illustrative code sketch to ground the constraints, not a proposal, just a way to make the constraints concrete

Show this to the user, then proceed to Step 2.

### 2. Develop alternatives

Develop at least two **radically different** interfaces for the deepened module.
Use independent agents only when the repository instructions and available tools permit delegation.
Otherwise develop the alternatives directly and state that they are not independent.

Use a separate technical brief for each alternative: file paths, coupling, dependency category, and seam contents.
Give each design a different constraint:

- Minimize the interface and maximize leverage per entry point.
- Explore flexibility for the identified use cases.
- Optimize for the most common caller.
- Consider ports and adapters for cross-seam dependencies when appropriate.

Include [SKILL.md](SKILL.md) vocabulary and the project's existing domain language in each brief.

Each design includes:

1. Interface (types, methods, params, plus invariants, ordering, error modes)
2. Usage example showing how callers use it
3. What the implementation hides behind the seam
4. Dependency strategy and adapters (see [DEEPENING.md](DEEPENING.md))
5. Trade-offs: where leverage is high, where it's thin

### 3. Present and compare

Present designs sequentially so the user can absorb each one, then compare them in prose. Contrast by **depth** (leverage at the interface), **locality** (where change concentrates), and **seam placement**.

After comparing, give your own recommendation: which design you think is strongest and why. If elements from different designs would combine well, propose a hybrid. Be opinionated: the user wants a strong read, not a menu.
