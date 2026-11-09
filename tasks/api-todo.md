# Task List: Local Work Item API

See [api-plan.md](./api-plan.md) for the approved contracts.

## Task 1: Detail reads
- [x] Add the application read model and detail query.
- [x] Return typed not-found failures.
- [x] Verify detail mapping with focused application tests.
Dependencies: None.

## Task 2: Paged reads
- [x] Add SQLite-backed paging and status, kind, and parent filters.
- [x] Enforce page 1, size 25, maximum size 100, and stable descending ordering.
- [x] Verify counts, filters, bounds, and ordering.
Dependencies: Task 1.

## Task 3: Mutation preconditions
- [x] Add optional expected versions to five existing-item commands.
- [x] Check versions inside transactions and return typed concurrency failures.
- [x] Verify stale, current, omitted, and no-op versions with unchanged audit behavior.
Dependencies: None.

## Task 4: Local HTTP host
- [x] Wire SQLite, buses, handlers, audit dispatch, error mapping, and OpenAPI.
- [x] Enforce loopback hosting, host checks, and browser-origin protections.
- [x] Verify Production OpenAPI and rejected unsafe requests.
Dependencies: None.

## Task 5: Read and create endpoints
- [x] Implement create, detail, and list endpoints in the WorkItems feature.
- [x] Verify Location, ETag, paging, JSON contracts, and durable creation.
Dependencies: Tasks 1, 2, 4.

## Task 6: Existing-item endpoints
- [x] Implement ready, cancel, dependencies, criteria, and decomposition endpoints.
- [x] Enforce If-Match with 428, 400, and 412 responses.
- [x] Verify every command route, no-op handling, domain failures, and audit persistence.
Dependencies: Tasks 3, 4.

## Checkpoint: Integration
- [x] Combine agent commits in an isolated worktree.
- [x] Run all solution tests and build without new warnings.
- [x] Verify real loopback HTTP behavior.
Dependencies: Tasks 5, 6.

## Task 7: Documentation and review
- [x] Update HTTP examples, human documentation, and affected knowledge.
- [x] Obtain a fresh independent PASS against the original plan.
- [x] Integrate reviewed changes while preserving unrelated edits.
- [x] Remove clean temporary worktrees.
Dependencies: Integration checkpoint.

## Review corrections

- [x] Declare the required create client header in OpenAPI without an If-Match header.
- [x] Declare minimum 1 for page and pageSize in OpenAPI.
- [x] Verify both published contracts with regression assertions.
- [x] Align the If-Match parser and OpenAPI schema for leading zeroes and integer overflow.
- [x] Verify the generated header pattern against accepted and rejected boundary values.

The first independent review found these two contract omissions and no runtime blocker.
The combined implementation passed 672 tests and a zero-warning build before these corrections.
The second independent review confirmed those corrections.
It found one remaining header schema mismatch at integer format boundaries.

## Completion

The final independent review returned PASS with no required issues.
It checked 26 additional numeric boundary values against the published header pattern.
The reviewed changes were fast-forward integrated at `db6a0bc`.
The integrated workspace passed 672 tests: 506 domain, 146 application, and 20 API.
The final solution build reported zero warnings and zero errors.
The coordinator preserved unrelated AGENTS.md edits and the separate EF Core migration worktree.
All four temporary API worktrees were removed after integration.
