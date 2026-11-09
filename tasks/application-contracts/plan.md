# Implementation Plan: Application Contracts

The user approved this plan on 2026-11-09.

## Goal

Consumers share application messages and response definitions through `Cylon.Application.Contracts`.
Contracts must not reference domain types directly or transitively.
Application maps between contract types and domain types.

## Current state

Contracts contains only a template class.
Application defines thirteen commands and two queries.
Commands return domain identity types.
Queries expose domain enums and identity types.
Application and Infrastructure duplicate work item projections.
HTTP endpoints build domain inputs and expose domain enums.

The baseline passes 539 domain tests, 148 application tests, and 20 API tests.

## Decisions

- Move all existing commands and queries into matching `Cylon.Application.Contracts` namespaces.
- Preserve command names, field meanings, query defaults, and expected-version behavior.
- Use GUIDs instead of domain identity wrappers in contract messages.
- Define contract mutation context, criteria, child specifications, and review criterion inputs.
- Define contract enums with existing names and numeric values.
- Return named contract response records from commands.
- Preserve `WorkItemReadModel` and `VerificationCriterionReadModel` names in Contracts.
- Keep the framework `PagedResponse<T>` envelope.
- Keep handlers, persistence ports, audit internals, and domain operations outside Contracts.
- Keep mappings in Application.
- Preserve HTTP routes, payload fields, enum serialization, errors, headers, and status codes.
- Preserve database formats and transaction behavior.
- Document the C# namespace and signature migration.
- Do not add compatibility shims or unrelated features.

## Execution

Each implementation agent uses a dedicated branch and worktree.
The coordinator does not implement application code.
Independent reviewers inspect the actual changes before integration.

### Foundation

One agent defines all contract types and shared mapping entry points first.
It adds the Application project reference without removing existing messages yet.
It verifies that Contracts builds without Domain.

### Parallel work item slice

The foundation agent migrates work item handlers, projections, endpoints, and their tests.
It owns Infrastructure adaptations, shared architecture tests, and related documentation.

### Parallel actor, execution, and review slice

A second agent migrates those handlers and their tests against the foundation commit.
It does not edit the first agent's files.

### Integration

Independent reviewers assess each slice in isolated worktrees.
The coordinator integrates only reviewed commits.
The coordinator runs the complete test suite and checks the final dependency boundary.
The coordinator removes only temporary worktrees created for this task.

## Acceptance criteria

1. All thirteen commands and both queries reside in Contracts.
2. Every command response uses a Contracts-owned object.
3. Query payloads use Contracts-owned DTOs and enums.
4. No public contract member references Domain, Application, or Infrastructure types.
5. Contracts has no direct or transitive dependency on Domain.
6. Application performs domain conversions without changing validation failures.
7. Mapping tests cover every supported enum value and invalid-input behavior.
8. Existing persistence, audit, concurrency, pagination, and API tests remain effective.
9. HTTP payload shapes and enum values remain unchanged.
10. The solution builds and all tests pass without skipped tests or new warnings.

## Verification

- Build `src/Cylon.Application.Contracts/Cylon.Application.Contracts.csproj`.
- Run focused application tests for each implementation slice.
- Run `tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj`.
- Run architecture tests for contract ownership and dependency isolation.
- Run `dotnet test Cylon.slnx`.
- Run `git diff --check`.

## Risks

| Risk | Mitigation |
|------|------------|
| C# consumers use old namespaces and domain signatures. | Update every repository consumer and document the new signatures. |
| Enum conversion changes accepted values. | Preserve numeric values and test valid and invalid mappings. |
| Input mapping dereferences invalid nested data. | Preserve existing validation before conversion. |
| Parallel agents edit shared files. | Establish contracts first and assign exclusive file ownership. |
| Other sessions update this repository. | Preserve existing work and check integration conditions before applying changes. |

## Open questions

None. The user approved the complete boundary migration.
