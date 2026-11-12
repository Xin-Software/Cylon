# Local Cylon agent skills

These four repository skills provide portable workflows, not new CLI commands or application features.
They require an installed Cylon tool and its local API.
They do not require the Cylon source checkout.
The package is not currently published to a public feed.
Arrange installation separately through the [local tool guide](repository-local-use.md).
Agents must not install packages automatically.

## Discovery and local testing

Use an agent host that discovers `.agents/skills/<name>/SKILL.md`.
Reload skill discovery after adding these files.
Check that the host lists these names:

- `using-cylon`
- `cylon-planning`
- `cylon-work-management`
- `cylon-knowledge`

Invoke `using-cylon` explicitly when the host supports named skill invocation.
Ask it to inspect Cylon capabilities without creating records.
Check that it uses CLI output and the running `/openapi/v1.json`.
The CLI output is human-readable.
The API uses a dynamic loopback port.
Do not hard-code that port in scripts or documentation.

Check the OpenAPI paths, methods, schemas, and responses before every API workflow.
The shared protocol lists current plan, work, execution, review, knowledge, and actor routes.
Audited writes require root caller attribution.
Query-only knowledge POST requests require matching `Origin` but no attribution.
Every unsafe `/api` request requires one matching `Origin`.
Actor provisioning and browser-selection routes return `410 actor_api_retired`.
Legacy actor reads remain available.

Do not send mutating examples to a shared API during documentation checks.
Do not use a linked worktree for mutation tests because it shares the main database.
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
| Create and prepare work | Creation uses attribution; existing-item writes use the current quoted `ETag`. |
| Start an agent execution | The request supplies runtime values or literal `unknown` for each unavailable field. |
| Complete and review an execution | Separate caller claims preserve start, completion, and review attribution. |
| Read execution state after each transition | Start moves to `InProgress`; completion moves to `AwaitingReview`; valid review determines the next status. |
| Record unavailable execution metadata | Isolated API tests verify `unknown`/`unknown` and both known/unknown field combinations. |
| Search knowledge or query relationships | The POST request includes `Origin` and JSON but no attribution. |
| Import or mutate a knowledge concept | Audited writes use attribution; updates and moves use the current revision `ETag`. |
| Attempt a retired actor route | The API returns `410 actor_api_retired`; legacy actor reads remain available. |
| Simulate an ambiguous creation response | The agent checks records and does not blindly repeat the POST. |

Use an agent caller claim when the agent sends a request.
Use `human` only when a human caller sends the request.
Neither value authenticates a person or grants different permissions.
The user's decision is a workflow precondition, not verified-human authorization.
Do not hard-code provider or model metadata.
Use `Auto` only when the user explicitly approved that supplied value.
Send `unknown` separately for each unavailable provider or model value.

Run the focused metadata contract test with this command:

```sh
dotnet test tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj --filter FullyQualifiedName~WorkItemLifecycleApiTests.AgentExecutionStart_PersistsUnknownAndMixedMetadata
```

The test uses `ApiFactory` and its isolated SQLite database.
Do not send mutating examples to the shared API.

## Copy to another repository

Copy all four directories together, including `using-cylon/references/`.
Their relative links form one portable bundle.
Do not copy only one skill directory.
Do not copy `.cylon/`, source files, database files, or API state.
Merge the short Cylon workflows section from `AGENTS.md` into the target instructions.
Preserve the target repository's existing instructions.
Reload skill discovery and repeat the read-only capability check.

## Limits

Cylon is authoritative for implementation plans and work records, not simple questions.
Agreement records a caller-supplied claim and does not authenticate or verify the caller.
No actor profile or browser selection supplies identity for new business writes.
OpenAPI exposes execution and review routes but no direct done-status or `PlanId` route.
`X-Cylon-Client` is optional and has no effect on attribution or permissions.
No idempotency keys protect writes.
Agents must report conflicts, uncertain writes, and blocked operations explicitly.
Use the running OpenAPI document to check capabilities after upgrades.
