# Application Contracts Tasks

See [the approved plan](plan.md).

## Foundation

- [x] Define all contract messages, responses, DTOs, enums, and supporting inputs.
- [x] Add the Application reference and shared mapping entry points.
- [x] Verify the Contracts build and dependency isolation.

Verification: The additive foundation passes all 709 tests and the solution build.
The Contracts project builds separately without Domain.

Dependencies: None.

## Work item slice

- [x] Migrate work item handlers, read projections, and HTTP endpoints.
- [x] Update callers and focused tests.
- [x] Add contract architecture and mapping regression tests.
- [x] Update affected documentation and knowledge.
- [x] Pass independent review.

Dependencies: Foundation.

## Actor, execution, and review slice

- [x] Migrate handlers and all related callers and tests.
- [x] Preserve validation, domain events, and transactional behavior.
- [x] Verify focused tests and enum mappings.
- [x] Pass independent review.

Dependencies: Foundation. This slice runs in parallel with the work item slice.

## Integration checkpoint

- [x] Integrate reviewed changes.
- [x] Run the complete solution tests.
- [x] Verify the domain-free Contracts boundary.
- [x] Verify whitespace and final change scope.
- [x] Remove task-specific temporary worktrees.

Dependencies: Both implementation slices.

Combined verification passed 739 tests: 539 domain, 180 application, and 20 API tests.
No tests were skipped.
The implementer corrected the new nullable warnings.
The corrected revision passes all 739 tests without warnings or skipped tests.
The final independent review passed at revision `a168777`.
The coordinator applied the reviewed changes without changing existing unrelated edits.
The integrated workspace passes all 739 tests without warnings or skipped tests.
The coordinator restored the changed project reference graph before the final test run.
