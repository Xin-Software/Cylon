# How repository setup maps to Cylon

The proposed `cylon init` configures repository guidance and installs Cylon skills in one offline invocation.
The comparison uses Matt Pocock’s revision `abeeaf95660ba9e8b7c753eb38f441ca707a8823`.
The following decisions describe proposed behavior. The approved delivery contract will specify exact file placement and upgrade rules.

## Installation and repository inspection

Upstream distributes skills through agent installers. A user then invokes the setup skill once per repository.
Cylon already packages core skills and optional engineering and productivity groups.
Its installer copies missing files and skips existing files.
Cylon should author the guidance, ship it inside its CLI package, and own subsequent revisions. [Installation guide][install] · [Current installer](../src/Cylon.Cli/SkillInstaller.cs)

| Input or condition | Upstream action | Proposed CLI responsibility |
| --- | --- | --- |
| Git remotes and configuration | Setup inspects the host and proposes a tracker. | Resolve the Git worktree locally. Cylon holds plans and work items regardless of remote configuration. |
| Root instruction files | Setup checks both filenames and looks for an existing agent skills section. | Inspect both files before writing. Identify existing guidance and report conflicts by path. |
| Prior setup documents | Setup inspects `docs/agents/` and checks for prior output. | Preserve existing documents. Detect active references to obsolete workflow instructions. |
| Local issue files | Setup treats `.scratch/` as evidence of a local tracker. | Leave historical files in place. Route new work through Cylon. |
| Installed skills | Setup looks for a sibling or available `triage` skill. | Generate links from the selected Cylon catalog. Keep each link valid in its installation mode. |
| Workspace layout | Setup inspects `pnpm-workspace.yaml`, package workspace declarations, and `packages/*/src/`. | Honor existing domain boundaries. Package layout does not determine the work tracker or knowledge store. |

The upstream exploration and confirmation rules appear in the [setup procedure][setup].
Cylon currently resolves both Git roots, then installs skills relative to the invocation directory.
The installer contract must address nested invocation explicitly. [Repository discovery](../src/Cylon.Cli/RepositoryInitializer.cs) · [CLI dispatch](../src/Cylon.Cli/Program.cs)

## Tracker choice and consumers

Upstream presents its findings, recommends a choice, and collects one answer per unresolved section.
Its output `docs/agents/issue-tracker.md` supplies operating instructions for specification, ticket, triage, and wayfinding skills. [Setup procedure][setup]

| Upstream choice | Inputs, outputs, and external actions | Proposed Cylon equivalent |
| --- | --- | --- |
| GitHub | A matching remote selects the GitHub recommendation. The template defines issue, hierarchy, dependency, comment, label, and closure operations. | Point planning and work skills to local Cylon records, criteria, dependencies, executions, and reviews. |
| GitLab | A GitLab remote selects the GitLab recommendation, including self-hosted instances. The template uses issues, notes, links, and labels. | Use the same local record workflow for every Git host. |
| Missing hosted remote | Setup asks for the URL. It can initialize Git, add an origin, and validate access through `gh` or `glab`. Failure stops setup. | Require an existing Git worktree. Offline initialization requires neither remote configuration nor host credentials. |
| Local Markdown | The template defines feature directories, specifications, numbered tickets, status lines, comments, and map files under `.scratch/`. | Use plan IDs and linked work-item IDs. Keep prerequisites and results in the corresponding Cylon records. |
| Other tracker | The user describes the workflow. Setup writes custom operating instructions from that description. | Preserve existing human integration guidance. Report active instructions that assign authoritative planning or tracking elsewhere. |
| External contributions | Hosted templates disable PR or MR intake by default. Users can later enable it for triage. | Leave incoming contributions under repository policy. Starting Cylon work requires an explicit request or agreed scope. |
| Wayfinding | Tracker templates define a map, child tickets, dependencies, next eligible work, claiming, and resolution. | Use an agreed plan, linked items, dependency checks, assigned executions, and independent reviews where those methods apply. |

The three templates distinguish consumer operations from actions performed during initialization. [GitHub template][github] · [GitLab template][gitlab] · [Local template][local]

## Conditional triage configuration

When triage exists, setup offers default role names and accepts overrides.
It writes `docs/agents/triage-labels.md` and adds its reference to the instruction file.
For hosted trackers, setup creates missing labels using the host CLI.
Without triage, setup skips the question, file, instruction entry, and label creation. [Setup procedure][setup] · [Label template][labels]

| Upstream role | Proposed Cylon handling |
| --- | --- |
| `needs-triage` | Keep candidate work in backlog until someone prepares it. Backlog alone does not record a triage decision. |
| `needs-info` | Request the missing information. Record the open question with the relevant plan or work. |
| `ready-for-agent` | Prepare criteria and dependencies. Assign an agent when the item supports execution. |
| `ready-for-human` | Record the human handoff separately. Both executor types use the same ready state. |
| `wontfix` | Record the decision and use cancellation when the item's lifecycle permits it. |

The CLI should point skills to native lifecycle rules. Setup requires no remote labels or tracker-specific vocabulary. [Work management](../.agents/skills/cylon/cylon-work-management/SKILL.md)

## Domain information

Upstream writes consumer guidance to `docs/agents/domain.md`. The template tells engineering skills how to use terms and check decisions.

| Evidence | Upstream outcome | Proposed Cylon handling |
| --- | --- | --- |
| Single context | Setup defaults to root `GLOSSARY.md` and `docs/adr/` without a question. | Keep existing glossary and decision files. Point agents to relevant Cylon concepts and their cited sources. |
| Multiple contexts | Monorepo signals trigger a layout question. The root `GLOSSARY-MAP.md` points to context glossaries. | Preserve the map and scope. Consult relevant context sources when checking a concept. |
| Existing decisions | Consumers read relevant repository and `src/<context>/docs/adr/` decisions. They raise conflicts and use defined vocabulary. | Preserve existing decisions. Place new human documentation under `docs/` and maintain source-backed agent guidance in Cylon knowledge. |
| Missing domain files | Consumers proceed. Domain modeling creates files as terms or decisions emerge. | Initialize the workspace through existing CLI behavior. Create concepts and human documents when evidence supports them. |
| Legacy filenames | Setup offers to rename `CONTEXT.md` and `CONTEXT-MAP.md` with Git. It updates names in `docs/agents/domain.md`. | Preserve legacy paths and references. Report a conflicting active reference for human resolution. |

The domain template identifies domain modeling, grilling, and architecture exploration as consumers. [Domain template][domain] · [Knowledge guidance](../.agents/skills/cylon/cylon-knowledge/SKILL.md)

## Instruction edits and completion

Upstream previews the instruction block and selected documents before writing.
The user can edit the draft.
Setup prefers existing `CLAUDE.md`, then existing `AGENTS.md`.
When both exist, it edits only `CLAUDE.md`.
When neither exists, it asks which file to create. [Setup procedure][setup]

Setup replaces the existing agent skills section in place or inserts one.
It preserves surrounding instructions.
The section links tracker and domain guidance plus optional triage guidance.
Setup reports completion, names consuming skills, and tells users how to edit configuration. [Setup procedure][setup]

Cylon should use a deterministic filename rule and preserve user-authored sections.
The CLI should distinguish its managed content from earlier upstream output.
Its messages should identify installed guidance, preserved local edits, and conflicts.
Each successful rerun should leave matching content intact.
Generated instructions should link only installed Cylon assets and explain agreement, execution, review, and knowledge retrieval.

The current code supports local installation and workspace creation.
The proposed instruction edits, conflict handling, and upgrades require delivery work.
The design used main-workspace knowledge reference `concept:architecture/repository-local-cli`, revision 3.
The CLI sources confirm its installation and repository-discovery claims. [Installer](../src/Cylon.Cli/SkillInstaller.cs) · [Initializer](../src/Cylon.Cli/RepositoryInitializer.cs)

[install]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/README.md
[setup]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/setup-matt-pocock-skills/SKILL.md
[github]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/setup-matt-pocock-skills/issue-tracker-github.md
[gitlab]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/setup-matt-pocock-skills/issue-tracker-gitlab.md
[local]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/setup-matt-pocock-skills/issue-tracker-local.md
[labels]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/setup-matt-pocock-skills/triage-labels.md
[domain]: https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/setup-matt-pocock-skills/domain.md
