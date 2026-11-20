# Architecture report format

Write one static HTML file in a `.tmp/` folder at the root of the repository. Create the folder if necessary.
Use local CSS and inline SVG without external scripts or network dependencies.
Escape untrusted text and attributes.
Use accessible labels for diagrams.

## Structure

- Name the repository and report date.
- Explain the visual legend: module, seam, leakage, and deep module.
- Give each candidate a separate card and an anchor.
- End with the top recommendation and its reason.

## Candidate card

Show the title, recommendation strength, and dependency category.
List the relevant files.
Explain the problem and proposed change in concise language.
Show a before and after diagram.
Explain gains in leverage, locality, and testability.
Flag any existing decision that the proposal contradicts.

## Diagram patterns

Use the pattern that makes each candidate clear:

- Draw a dependency graph for calls and leakage.
- Draw boxes and arrows for a deep module and its internal parts.
- Use a cross-section to compare many shallow modules with a deeper module.
- Compare interface and implementation sizes with a mass diagram.
- Collapse a call tree to show which calls become internal.

Use restrained colours and generous spacing.
Use a distinct colour for leakage and another for warnings.
Keep the report readable without animation or interactivity.
