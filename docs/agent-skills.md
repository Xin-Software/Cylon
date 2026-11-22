# Cylon agent skills

Use the groups below to find the method or application workflow you need.
The skill name is the same in each supported agent host.

## Choose a workflow

| Request | Entry point |
|---|---|
| Explain existing behavior. | Answer directly from source. Use `cylon-knowledge` when the answer depends on a stored rule. |
| Decide what to build or resume an earlier design. | Use `cylon-planning`. With extra skills, explicitly invoke `to-plan` to synthesize a design discussion. |
| Divide agreed work into verifiable outcomes. | Use `cylon-work-management`. With extra skills, explicitly invoke `to-work-items` for the breakdown method. |
| Assign, resume, review, or retry work. | Use `cylon-work-management` with the agreed revision, item criteria, and execution history. |
| Check stored concepts against code. | Use `knowledge-review` for an ordered review. Use `cylon-knowledge` for a specific concept or source. |
| Resolve inconsistent domain terms. | With extra skills, use `domain-modeling` to check scoped concepts and related human decisions. |

## Cylon application

These five skills teach agents to use the installed Cylon tool and its local API.
They form a portable bundle.
Install Cylon through the [local tool guide](repository-local-use.md).

| Skill | Use |
|---|---|
| [using-cylon](../.agents/skills/cylon/using-cylon/SKILL.md) | Discover the local API and select an application workflow. |
| [cylon-planning](../.agents/skills/cylon/cylon-planning/SKILL.md) | Create and revise plans and record agreement. |
| [cylon-work-management](../.agents/skills/cylon/cylon-work-management/SKILL.md) | Prepare work items and record executions and reviews. |
| [cylon-knowledge](../.agents/skills/cylon/cylon-knowledge/SKILL.md) | Retrieve evidence, trace source impact, and maintain the stored corpus. |
| [knowledge-review](../.agents/skills/cylon/knowledge-review/SKILL.md) | Review the oldest concepts against current code and record findings. |

## Engineering

These skills teach engineering methods in the Cylon repository.
They use the application skills for plans, work items, and stored evidence.

| Skill | Use |
|---|---|
| [code-review](../.agents/skills/engineering/code-review/SKILL.md) | Review changes against repository rules and agreed requirements. |
| [codebase-design](../.agents/skills/engineering/codebase-design/SKILL.md) | Design module boundaries and compare interfaces. |
| [diagnosing-bugs](../.agents/skills/engineering/diagnosing-bugs/SKILL.md) | Reproduce a fault and verify its cause and fix. |
| [domain-modeling](../.agents/skills/engineering/domain-modeling/SKILL.md) | Test domain language and record durable decisions. |
| [grill-with-docs](../.agents/skills/engineering/grill-with-docs/SKILL.md) | Test a design against its domain evidence and document decisions. |
| [improve-codebase-architecture](../.agents/skills/engineering/improve-codebase-architecture/SKILL.md) | Find and assess opportunities to simplify module interfaces. |
| [prototype](../.agents/skills/engineering/prototype/SKILL.md) | Answer a logic or interface question with disposable code. |
| [research](../.agents/skills/engineering/research/SKILL.md) | Investigate a question and report source evidence and limits. |
| [tdd](../.agents/skills/engineering/tdd/SKILL.md) | Develop behavior through failing tests and focused changes. |
| [to-plan](../.agents/skills/engineering/to-plan/SKILL.md) | Turn a design discussion into a Cylon plan. |
| [to-work-items](../.agents/skills/engineering/to-work-items/SKILL.md) | Turn an agreed plan into verifiable work items. |

Cylon authors and releases the catalog in its CLI package.
The engineering and productivity groups adapt material from revision `abeeaf95660ba9e8b7c753eb38f441ca707a8823`. [Upstream baseline](https://github.com/mattpocock/skills/tree/abeeaf95660ba9e8b7c753eb38f441ca707a8823)
The engineering skills retain individual MIT notices.
The productivity group ships its [MIT notice](../.agents/skills/productivity/LICENSE).
Keep these notices with the adaptations.

## Productivity

These skills support decisions, communication, handoffs, teaching, and agent guidance.
See the [productivity catalog](../.agents/skills/productivity/README.md) for the skills and their invocation modes.

Use explicit invocation for `grill-with-docs`, `improve-codebase-architecture`, `to-plan`, and `to-work-items`.
These skills declare their invocation policy in frontmatter and Codex metadata.

## Discovery and local testing

Use an agent host that discovers skills under `.agents/skills/<group>/<name>/SKILL.md`.
If the host only reads flat directories, register the grouped skills through its supported discovery settings.
Keep their relative links intact.
Reload skill discovery after adding these files.
Check that the host lists these names:

- `using-cylon`
- `cylon-planning`
- `cylon-work-management`
- `cylon-knowledge`
- `knowledge-review`

Invoke `using-cylon` explicitly when the host supports named skill invocation.
Ask it to inspect Cylon capabilities without creating records.
Check that it uses CLI output and the running `/openapi/v1.json`.
The CLI output is human-readable.
The API uses a dynamic loopback port.
Do not hard-code that port in scripts or documentation.

Check the OpenAPI paths, methods, schemas, and responses before every API workflow.
The application skills describe each route family and link to the shared HTTP protocol.
Audited writes require root caller attribution.
Every knowledge request requires the branch-bound `X-Cylon-Workspace` ID.
Query-only knowledge POST requests require matching `Origin` but no attribution.
Every unsafe `/api` request requires one matching `Origin`.
Actor provisioning and browser-selection routes return `410 actor_api_retired`.
Legacy actor reads remain available.

Do not send mutating examples to a shared API during documentation checks.
Use a separate clone for mutation tests. Linked worktrees share plan and work records.
Use a disposable repository or isolated test host with its own database.
Use the code under test and verify its generated OpenAPI before sending requests.
Never read API state files or write SQLite directly.
Do not run `cylon init` without permission for the disposable repository.
Do not stop an API that another task shares.

If examples need runtime checks, use a test API backed by that disposable database.
Keep its lifecycle control token separate from business requests.
Send the control token only to configured `/_cylon` control routes.
Never send that token to work, plan, or knowledge routes.
Stop only the disposable API after testing.
Remove the disposable repository after shutdown.

Check these cases against the current source contract:

| Case | Expected result |
|---|---|
| Inspect OpenAPI route and body schemas | Every example uses a registered route and current request DTO. |
| Submit an audited write without attribution | The API returns `400 invalid_attribution` without a state change. |
| Submit obsolete actor identity fields | The API returns `400 legacy_attribution_not_supported`. |
| Omit or mismatch `Origin` on an unsafe API request | The API returns `400 same_origin_required` or `400 cross_origin_request`. |
| Create a plan and change its checklist | Creation uses attribution; existing-plan writes use `ETag` and body `expectedRevision`. |
| Record plan agreement after the user's decision | The API records a caller claim and does not verify human identity. |
| Create and prepare work | Creation accepts an optional `planId`. Existing-item writes use the current quoted `ETag`. |
| Start an agent execution | The request supplies runtime values or literal `unknown` for each unavailable field. |
| Complete and review an execution | Separate caller claims preserve start, completion, and review attribution. |
| Read execution state after each transition | Start moves to `inProgress`; completion moves to `awaitingReview`; valid review determines the next status. |
| Record unavailable execution metadata | Isolated API tests verify `unknown`/`unknown` and both known/unknown field combinations. |
| Search knowledge or query relationships | The POST request includes `Origin` and JSON but no attribution. |
| Import or mutate a knowledge concept | Audited writes use attribution; updates and moves use the current revision `ETag`. |
| Attempt a retired actor route | The API returns `410 actor_api_retired`; legacy actor reads remain available. |
| Simulate an ambiguous creation response | The agent checks records and does not blindly repeat the POST. |

Use an agent caller claim when the agent sends a request.
Use `human` only when a human caller sends the request.
Both values record unverified caller claims.
Get the user's agreement before the workflow records that decision.
Do not hard-code provider or model metadata.
Use `Auto` only when the user explicitly approved that supplied value.
Send `unknown` separately for each unavailable provider or model value.

Run the focused metadata contract test with this command:

```sh
dotnet test tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj --filter FullyQualifiedName~WorkItemLifecycleApiTests.AgentExecutionStart_PersistsUnknownAndMixedMetadata
```

The test uses `ApiFactory` and its isolated SQLite database.

## Install in another repository

Run `cylon init` to install the five core skills and configure agent guidance.
Use `cylon init --with-extra-skills` for all eleven engineering and seven productivity skills.
Reload skill discovery and repeat the read-only capability check.
See the [repository setup guide](repository-local-use.md) for file placement, upgrades, and conflict recovery.

## Diagnostic template check

Run the shell regression check with this command:

```sh
python3 -B -m unittest discover -s tests/agent-skills -p 'test_templates.py'
```

## Application limits

Check the running OpenAPI contract after an upgrade.
Use `planId` during work item creation to link the item to a plan.
Review determines the final work item status.
When a write fails or has an uncertain outcome, follow the shared protocol and report the stored result.
