# Use Cylon with coding agents

Cylon installs project guidance and skills for coding agents. Run `cylon init` from a Git worktree on a named branch.

Cylon registers the checkout. It installs the default Cylon and knowledge skills.

Run this command to include the optional engineering and productivity skills:

```sh
cylon init --with-extra-skills
```

The setup adds or updates Cylon's managed section in `AGENTS.md` or `CLAUDE.md`.
It preserves text outside that section.

## Common workflows

Use `/what-next` to choose a skill for your task.

Use `/to-plan` to record an agreed plan.
Use `/to-work-items` to break the plan into work items.

Use `/implement` to carry out one work item.
Use `/implement-plan` to coordinate a full plan.

Use `/code-review` to review changes against the project standards and plan.

Use `/retrieve-knowledge` before planning, diagnosis, code changes, and review.
Simple file lookups do not require a search.
Check stored claims against current code, which remains authoritative.
Use `/write-knowledge` to correct stale concepts and source references.
Record only verified, durable context that code does not readily explain.

## Resolve a setup conflict

If setup reports a conflict, read the reported file and location.
Save any local instructions before you change them.

Move custom instructions outside Cylon's managed section.
Then run `cylon init` again.

See [Use Cylon locally](repository-local-use.md) for project setup.
