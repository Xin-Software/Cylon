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
| Record plan agreement after the user's decision | The API stores caller-supplied attribution but does not verify human identity. |
| Create work, set criteria, and request readiness | The API records each supported operation; the agent reads the resulting status. |
| Use execution and review routes | The agent follows the current OpenAPI contract and reads the resulting status. |
| Import an approved sample bundle and search | The agent checks references, revisions, completeness, and coverage warnings. |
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
Actor provisioning and browser selection routes return `410 actor_api_retired`.
The API can record agreement claims, but it does not authenticate or verify the caller.
OpenAPI exposes execution and review routes but no direct done-status or `PlanId` route.
Ordinary work-item writes require a root caller `attribution` claim and do not require the client header.
They still require JSON, a matching `Origin`, and `If-Match` for existing-item mutations.
Audited writes use caller-supplied attribution; `X-Cylon-Client` is optional and ignored.
There are no idempotency keys.
Agents must report conflicts, uncertain writes, and blocked operations explicitly.
Use the running OpenAPI document to check capabilities after upgrades.
