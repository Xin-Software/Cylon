# Local Cylon agent skills

These four repository skills provide portable workflows, not new CLI commands or application features.
They require an installed Cylon tool and its local API.
They do not require the Cylon source checkout.
The package is not currently published to a public feed.
Arrange installation separately through the [local tool guide](repository-local-use.md).
Agents must not install packages automatically.

## Discovery and local testing

Use an agent host that discovers `.agents/skills/<name>/SKILL.md`.
Reload its skill discovery after adding these files.
Check that it lists these names:

- `using-cylon`
- `cylon-planning`
- `cylon-work-management`
- `cylon-knowledge`

Invoke `using-cylon` explicitly if the host supports named skill invocation.
Ask it to inspect Cylon capabilities without creating records.
Check that it uses CLI output and the running `/openapi/v1.json`.
The CLI output is human-readable.
The API uses a dynamic loopback port.

Use a new disposable Git repository for mutation tests.
A linked worktree is not isolated because it shares the main checkout's Cylon database.
Copy all four skill directories into that test repository.
Initialize Cylon there only after confirming the repository path.
Start the API with `cylon start`.
Use only its reported address.
Never inspect the API state file or write SQLite directly.

Test these cases against the running OpenAPI contract:

| Case | Expected result |
|---|---|
| Create and read a draft plan | The API returns its ID, draft status, revision, version, and ETag. |
| Add a checklist item with current revision and ETag | The API returns 200; the subsequent read shows the item. |
| Repeat a stale conditional write | The API returns 412; the agent re-reads instead of blindly retrying. |
| Request plan approval without a configured human | The agent reports a blocker and does not impersonate a human. |
| Create work, set criteria, and request readiness | The API records each supported operation; the agent reads the resulting status. |
| Run an execution and review with real provider and model metadata | The agent verifies stored `inProgress` before implementation and verifies later transitions through item and history reads. |
| Start with both provider and model unavailable | The seeded-agent test stores `"unknown"` in both fields and verifies `inProgress`. |
| Start with a known provider and unavailable model | The seeded-agent test preserves `"example-provider"`, stores `"unknown"` for model, and verifies `inProgress`. |
| Start with an unavailable provider and known model | The seeded-agent test stores `"unknown"` for provider, preserves `"example-model"`, and verifies `inProgress`. |
| Start without one or both metadata values | The agent does not infer concrete values from `Auto` or profile defaults. |
| Request direct `done` status or `PlanId` linking | The agent reports the unsupported capability. |
| Preview and apply an approved sample bundle, then search | The agent checks captured input, conflicts, unresolved warnings, references, revisions, completeness, and coverage. |
| Retry a submitted bundle after an uncertain response | The same submission ID returns its durable preview or committed outcome. |
| Create, update, and move a concept | Conditional writes return revision ETags; the old reference still resolves. |
| Simulate an ambiguous creation response | The agent investigates records and does not blindly repeat the POST. |

Stop only the disposable repository's API when testing ends.
Never stop an API that other work shares.
Remove the disposable repository after shutdown.

## Copy to another repository

Copy the four directories together, including `using-cylon/references/`.
Their relative links form one portable bundle.
Do not copy only one skill directory.
Do not copy `.cylon/`, source files, database files, or API state.
Merge the short Cylon workflows section from `AGENTS.md` into the target instructions.
Preserve that repository's existing instructions.
Reload discovery and repeat the read-only capability check.

## Limits

Cylon is authoritative for implementation plans and work records, not simple questions.
Agents cannot create actors or perform human agreement.
The HTTP API supports execution, completion, review, and recovery.
Work reaches `done` only through a successful review after all criteria pass and child branches close.
The HTTP API still cannot set work-item `PlanId`.
The client header provides attribution, not authentication.
Plan, work-item, and concept creation do not have idempotency keys.
Knowledge imports use durable submission IDs and explicit preview/apply requests.
Agents must report conflicts, uncertain writes, and blocked operations explicitly.
Use the running OpenAPI document to check capabilities after upgrades.
