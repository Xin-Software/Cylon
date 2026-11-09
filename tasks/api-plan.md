# Implementation Plan: Local Work Item API

## Approved scope

The user requested this implementation after the API design discussion.
The API serves a browser UI and local agents through loopback HTTP.
SQLite remains the only persistence implementation.
Minimal API feature folders mirror the domain folders.
Routes have no version segment. OpenAPI describes the public contract.
No login, automatic retries, or idempotency storage enters this scope.
The existing domain plan and its pending human review remain unchanged.

## Contracts

- The route group is `/api/work-items`.
- POST `/` creates an item and returns 201 with `{ id }` and a Location header.
- GET `/{id}` returns an item detail response and a quoted integer ETag.
- GET `/` returns the existing `PagedResponse<T>` shape.
- POST `/{id}/ready` and POST `/{id}/cancel` invoke lifecycle commands.
- PUT `/{id}/dependencies` and PUT `/{id}/verification-criteria` replace collections.
- POST `/{id}/decomposition` creates children atomically and returns their IDs.
- Existing-item mutations require one quoted positive integer in `If-Match`.
- Missing, malformed, and stale preconditions return 428, 400, and 412.
- Successful existing-item commands return 200 with identifiers, without a post-commit read.
- All failures use ProblemDetails with a stable code and trace identifier.
- Domain validation returns 400. Business-rule violations return 409. Missing items return 404.
- JSON uses camel-case names, GUID strings, and string enums without integer values.
- The server supplies mutation timestamps through `TimeProvider`.
- Browser and agent actor IDs come from server configuration, not request bodies.
- Mutations require `X-Cylon-Client: browser` or `X-Cylon-Client: agent`.
- These client labels identify audit attribution, not authenticated identities.
- Browser requests must use the same origin. Cross-origin mutations must fail.
- Explicit JSON bodies and the required custom header prevent ordinary cross-site form mutations.
- Reject non-loopback hosts and non-loopback listening configuration.
- OpenAPI remains available outside Development.
- Do not add a browser UI in this change.

## Paging and reads

Page defaults to 1. Page size defaults to 25 and cannot exceed 100.
Invalid values return 400 without clamping.
Ordering uses creation time descending, then ID descending.
Optional filters cover status, kind, and parent ID.
Application queries dispatch through `IQueryBus`.
Infrastructure performs bounded list reads and filtered counts against SQLite.

## Parallel contracts

The application read model is `Cylon.Application.WorkItems.WorkItemReadModel`.
It exposes the aggregate's public fields with plain GUID IDs and existing domain enum types.
`GetWorkItemQuery(WorkItemId WorkItemId)` returns this model.
`ListWorkItemsQuery(int Page = 1, int PageSize = 25, WorkItemStatus? Status = null,
WorkItemKind? Kind = null, WorkItemId? ParentId = null)` returns `PagedResponse<WorkItemReadModel>`.

The five existing-item commands gain a final optional `int? ExpectedVersion = null` parameter.
Existing trusted application callers retain their current behavior.
HTTP callers must always supply the precondition.
Handlers check it after loading the item inside the existing command transaction.
`Xin.Libs.Results.ConcurrencyError(string Message)` represents a typed stale-version failure.
Work-item stale-save errors use the same type, rather than message matching.

## Work allocation

1. The query agent implements detail and paged reads, SQLite support, and focused tests.
2. The concurrency agent implements transaction-scoped version checks and focused tests.
3. The API agent implements endpoints, local protections, OpenAPI, HTTP tests, and user documentation.
4. The coordinator combines their commits in an isolated integration worktree.
5. A fresh review agent reviews the combined changes against this plan.
6. Implementers correct required review findings before integration.
7. The coordinator integrates only reviewed changes and preserves unrelated working-tree edits.

Each implementation agent uses its own branch and Git worktree.
Agents own disjoint source surfaces. Shared contracts above remove implementation dependencies.
The API agent verifies the combined application contracts after the other agents finish.
The coordinator arranges independent review because nested delegation is unnecessary.

## Verification

- Query tests verify filters, deterministic paging, total counts, invalid inputs, and missing items.
- Concurrency tests verify stale commands change neither persisted state nor audit records.
- Existing application callers and no-op commands preserve their behavior.
- HTTP tests verify all eight routes, headers, JSON, errors, local protections, and OpenAPI.
- File-backed tests verify persistence across host recreation.
- The final solution test run passes with no new build warnings.
- A real loopback HTTP check verifies readiness, creation, reads, preconditions, and OpenAPI.

## Risks

- SQLite payload queries must match actual stored JSON names and remain parameterized.
- Local HTTP still needs protection against malicious websites and DNS rebinding.
- Manual repetition after uncertain creation can duplicate work. Documentation must explain this.
- A separate EF Core migration worktree exists. This implementation does not change or integrate it.
- Actor IDs are local attribution configuration, not proof of caller identity.

## Baseline verification

Before implementation, `dotnet test Cylon.slnx --no-restore --verbosity minimal` passed 619 tests.
The run included 506 domain tests and 113 application tests, with no failures or skipped tests.

## Implementation outcome

Three isolated agents implemented queries, concurrency, and the HTTP feature in parallel.
Independent reviews identified OpenAPI metadata omissions and an integer-boundary schema mismatch.
The HTTP implementer corrected each issue and added regression assertions.
The final fresh reviewer returned PASS.
The coordinator integrated the reviewed changes at `db6a0bc`.
The integrated solution passed 672 tests and built without warnings or errors.
Real Production HTTP checks verified OpenAPI, creation, reads, paging, preconditions, origin rejection, and durable SQLite auditing.
The coordinator stopped the test server and removed its temporary database.
The coordinator removed all four clean API worktrees and preserved unrelated work.
