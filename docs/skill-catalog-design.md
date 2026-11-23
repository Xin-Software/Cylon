# Proposed Cylon skill catalog

This document records the original catalog decision.
The [current skill guide](agent-skills.md) describes the upstream rebase and installed workflows.

Keep five core skills and eighteen optional skills. Use the existing public names.
Cylon owns their instructions, tests, and release schedule.
Use the upstream methods as design inputs. Implement repository setup in the CLI.

## Comparison baseline

Cylon commit `6da34e5` packages three directories. The package definition selects every file beneath each directory.
The installer always selects the Cylon directory. The extra option adds both remaining directories. [Package definition](../src/Cylon.Cli/Cylon.Cli.csproj) · [Installer](../src/Cylon.Cli/SkillInstaller.cs)

The pinned tree contains 39 skills. Engineering contains 20, productivity seven, miscellaneous four, and in-progress eight.
The observed upstream main commit matched the pin. This comparison found no later changes. [Pinned upstream tree](https://github.com/mattpocock/skills/tree/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills)

The following decisions describe the proposed release. Existing skill names identify Cylon destinations unless the table says otherwise.

## Engineering methods

| Upstream skill | Cylon decision and method |
|---|---|
| ask-matt | Revise the Cylon skill guide with routes from common requests. A personal advisor adds another entry point. |
| code-review | Retain both review axes. Reviewers compare the actual changes with repository standards and agreed criteria. |
| codebase-design | Retain module depth, seams, and alternative interface designs. These methods also support architecture reviews. |
| diagnosing-bugs | Retain the reproduction loop, competing causes, instrumentation, and regression checks. |
| domain-modeling | Revise guidance on domain language. Record agent concepts in knowledge and durable human decisions under `docs/`. |
| grill-with-docs | Retain the explicit design interview. Link decisions to evidence through domain-modeling and Cylon planning. |
| implement | Revise cylon-work-management with one orchestration example. Use agreed scope, dependency order, and named execution owners. |
| implement-spec | Cover assigned implementation through the same example. Delegates verify their execution and submit evidence for independent review. |
| improve-codebase-architecture | Retain the architecture survey, candidate comparisons, and user selection before redesign. |
| pr | Omit PR drafting. Repositories control their own PR templates and publication process. |
| prototype | Retain disposable logic and interface experiments. Capture the decision that the experiment supports. |
| research | Retain primary-source investigation, cited evidence, and explicit limits. |
| retro | Omit a session retrospective command. Review histories already supply evidence for requested process investigations. |
| setup-matt-pocock-skills | Replace repository setup with native `cylon init`. The CLI supplies the shared conventions. |
| tdd | Retain behavior-driven test selection, red-green cycles, and interface-focused checks. |
| to-spec | Revise to-plan. Synthesize the request into a Cylon plan with observable criteria and explicit agreement. |
| to-tickets | Revise to-work-items. Derive verifiable work slices with real dependency edges from the agreed revision. |
| triage | Revise cylon-work-management with preparation and recovery decisions. Document unsupported external roles without adding tracker labels. |
| wayfinder | Revise cylon-planning with dependent discovery decisions for large changes. Use linked work after agreement. |
| wizard | Omit interactive shell generation. Native init must work unattended. Other provisioning requires project-specific instructions. |

See the [upstream engineering sources](https://github.com/mattpocock/skills/tree/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering) and [Cylon engineering sources](../.agents/skills/engineering).

## Productivity methods

| Upstream and Cylon name | Proposed use |
|---|---|
| grill-me | Retain the explicit interview entry point. Delegate question ordering to grilling. |
| grilling | Retain the shared decision interview. Resolve prerequisite questions first. |
| handoff | Retain the explicit transfer. Include current record identifiers, execution ownership, evidence, and outstanding decisions. |
| teach | Retain teaching sessions and learner-selected workspaces. Keep learning records separate from project work items. |
| to-questionnaire | Retain the explicit questionnaire for decisions requiring another person's evidence. |
| wait-what | Retain the explicit request for a clearer explanation. |
| writing-for-agents | Revise the instructions for Cylon-owned skills. Test packaged pointers and invocation policy in each install mode. |

See the [upstream productivity sources](https://github.com/mattpocock/skills/tree/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/productivity) and [Cylon productivity sources](../.agents/skills/productivity).

## Miscellaneous and in-progress methods

| Upstream skill | Proposed decision |
|---|---|
| git-guardrails-claude-code | Omit Claude-specific Git hooks. Repository owners control host policy. |
| migrate-to-shoehorn | Omit this TypeScript test migration. It requires a particular library. |
| scaffold-exercises | Omit course scaffolding. Its directory conventions serve a specific teaching workflow. |
| setup-pre-commit | Omit the Husky setup. Cylon already manages repository hooks for knowledge events. |
| chief-of-staff | Fold long-running coordination into the work-management example. Track dependencies and execution ownership across sessions. |
| claude-handoff | Keep the portable handoff skill. Omit host-specific background session launch. |
| loop-me | Use grilling for workflow decisions. A separate software-factory interview duplicates its question method. |
| setup-ts-deep-modules | Keep codebase-design for module boundaries. Omit TypeScript dependency-cruiser configuration. |
| software-factory | Omit the experimental factory vocabulary. Cylon already defines plans, work items, executions, and reviews. |
| writing-beats | Omit article sequencing. The catalog serves repository work and agent instructions. |
| writing-fragments | Omit exploratory article drafting for the same reason. |
| writing-shape | Omit article structure and editing for the same reason. |

See the [miscellaneous sources](https://github.com/mattpocock/skills/tree/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/misc) and [in-progress sources](https://github.com/mattpocock/skills/tree/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/in-progress).

## Cylon core

| Cylon-only entry | Proposed responsibility |
|---|---|
| using-cylon | Retain API discovery and routing. Point generated repository instructions here. |
| cylon-planning | Revise agreement guidance with multi-session discovery decisions. Preserve revision checks. |
| cylon-work-management | Revise preparation, assignment, execution, review, and recovery examples. Preserve ownership checks. |
| cylon-knowledge | Retain workspace-scoped evidence retrieval and revision-safe concept updates. |
| knowledge-review | Retain oldest-first review and source verification. Count this fifth entry in discovery checks and documentation. |

The current guide says four core skills and lists five. Its discovery checklist names four.
Use all five names in the release checks. [Skill guide](agent-skills.md) · [Core sources](../.agents/skills/cylon)

## Installed dependencies and notices

The default group resolves its Markdown file references within its own tree.
Extra skills need core, engineering, and productivity together.
For example, grill-with-docs links to grilling, domain-modeling, and cylon-planning.
Keep the shared HTTP protocol, design references, teaching templates, and diagnostic shell template beside their consumers.

The productivity README links outside the deployed tree to `../../../docs/agent-skills.md`.
Remove that package dependency or point to a shipped guide.
Validate relative paths and heading anchors in the installed tree.
Check script references and format filenames in ordinary text too. [Productivity README](../.agents/skills/productivity/README.md)

All 23 skill files declare a name and description. Nine entries restrict invocation to explicit requests.
Engineering restricts grill-with-docs, improve-codebase-architecture, to-plan, and to-work-items.
Productivity restricts grill-me, handoff, teach, to-questionnaire, and wait-what.
Each pairs its frontmatter restriction with disabled implicit invocation in Codex metadata.
Grilling and writing-for-agents supply interface metadata and allow implicit invocation.
The remaining twelve skills rely on their frontmatter without Codex metadata.
Preserve these policies. Treat the to-plan pointer to to-work-items as a user handoff. [Engineering sources](../.agents/skills/engineering) · [Productivity catalog](../.agents/skills/productivity/README.md)

All eleven engineering LICENSE files match the pinned upstream MIT notice byte-for-byte.
Preserve those notices in the release and installed files.
The productivity directory lacks a notice despite retaining identical material, including writing-for-agents and four teaching templates.
Ship the applicable MIT notice with those adaptations. Record their source revision in the maintained catalog.
The upstream pr skill also credits Dex Horthy and Humanlayer. Its material falls outside the proposed catalog. [Upstream license](https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/LICENSE) · [PR attribution](https://github.com/mattpocock/skills/blob/abeeaf95660ba9e8b7c753eb38f441ca707a8823/skills/engineering/pr/SKILL.md)

This inventory uses source packaging rules. Delivery verification must inspect the built package and exercise discovery in a clean installation.
