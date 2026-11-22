# How skills use Cylon records

This design connects the [proposed catalog](skill-catalog-design.md) to the Cylon plan and work-item lifecycle.

## Select the work

Answer a simple question directly. For example, explain the current installer default from its source.
When the answer depends on a stored rule, retrieve its concept and check its cited sources.
Only create a plan when the request requires coordinated work or a decision about implementation scope.

Use the core planning and work-management skills for record operations in both install modes.
The optional engineering skills add methods for shaping plans and dividing work.
Keep explicit invocation for both optional skills. A reference from one skill does not invoke the other.

| Upstream method | Cylon skill and output |
|---|---|
| Prepare a specification with `to-spec` | `to-plan` captures the problem, scope, exclusions, decisions, and observable acceptance checks in one Cylon plan. |
| Divide a specification with `to-tickets` | `to-work-items` derives independently verifiable outcomes from the agreed revision. Each item identifies its plan, criteria, and necessary dependencies. |
| Route and dispatch work | `using-cylon` discovers the local API. The coordinator uses `cylon-work-management` to assign eligible work and record its execution. |
| Resume multi-session design | `cylon-planning` retrieves the current revision and open decisions. Material scope changes require a revised plan and fresh user agreement. |

See the [planning method](../.agents/skills/engineering/to-plan/SKILL.md) and [work breakdown method](../.agents/skills/engineering/to-work-items/SKILL.md).

## Work one request through review

Consider a request to migrate existing knowledge into baseline events while preserving local review history.
The coordinator and implementer follow this sequence. The reviewer checks the actual diff and evidence in a separate assignment.

| Step | Action and observable check |
|---|---|
| 1. Establish scope | Create the plan through `POST /api/plans`. Add an acceptance check for local review history. Read the resulting draft. |
| 2. Agree | Obtain the user's agreement. Post to the plan's `/agreement` route. Verify `agreedRevision == revision` and `status == agreed`. |
| 3. Prepare | Create the migration item through `POST /api/work-items` with the agreed plan ID. Verify `backlog` and the stored plan link. |
| 4. Define evidence | Set the item's `/verification-criteria` and `/dependencies` with PUT requests. Include a check that replay preserves local review history. |
| 5. Start | Post to the item's `/ready` route. Verify prerequisite completion. Post to `/executions` with executor metadata. Verify `inProgress` and the open execution ID. |
| 6. Assign | Give the implementer the branch, worktree, plan revision, criterion IDs, dependencies, execution ID, ownership, and expected result. Verify the assignment against execution history. |
| 7. Complete | The implementer records checks and a commit through the execution's `/complete` route. Verify the stored outcome and `awaitingReview`. |
| 8. Review | A fresh reviewer posts every criterion result to the execution's `/review/success` route. A failed local-history criterion produces `rejected`. |
| 9. Rework | The coordinator starts another execution on the rejected item. The implementer corrects the failure, verifies the change, and completes that execution. |
| 10. Accept | Another fresh reviewer checks every criterion and submits the results. Verify `done`, both attempts, and both review records before integration. |

Each existing-record mutation needs its latest quoted ETag. Plan mutations also need the current content revision.
Attribute each request to its caller. After an uncertain response, reconcile the record and history before repeating a write.
A failed or abandoned execution uses the failure-review or decomposition route. Its reviewer records a cause and recovery decision.
Only check plan criteria supported by evidence. Obtain the required completion decision before closing the plan. [HTTP protocol](../.agents/skills/cylon/using-cylon/references/http.md)

### Verification evidence

The running OpenAPI contract exposes the listed methods, request bodies, and history routes.
The live migration item `3e4115ff-ab3f-4bd9-88da-24897295b8b4` links to plan `0d70fa5f-5524-4c58-9252-6515e0d7c70d`.
That plan reports agreement at revision 14. The item lists three prerequisites and two completed attempts.
Its first review failed one criterion covering local review history, indexes, embeddings, and source projections.
Its second review passed all four criteria. The item reports `done`.
Retrieve the item, its `/executions`, and its `/reviews` from the repository API to inspect this evidence.

Main-workspace concept `concept:domain/work-item-status-lifecycle`, revision 7, describes these transitions.
The [domain transition rules](../src/Cylon.Domain/WorkItems/WorkItem.cs) and [work-management workflow](../.agents/skills/cylon/cylon-work-management/SKILL.md) confirm the allowed paths.
The review records contain caller claims. The coordinator establishes independence through separate assignments.

## Translate triage decisions

| Upstream role | Cylon decision |
|---|---|
| `needs-triage` | Leave an unprepared item in backlog. Backlog has no separate triage marker. |
| `needs-info` | Identify the missing decision and ask the user. Keep unprepared work in backlog. A question alone cannot set `blocked`. |
| `ready-for-agent` | Prepare the item and select an agent at dispatch. Readiness has no executor-specific state. |
| `ready-for-human` | Prepare the same way and arrange a human handoff. Record the actual caller and executor information. |
| `wontfix` | Record the reason. Cancel eligible work through its cancellation route. Cancellation and successful review have distinct terminal states. |

The [setup mapping](skill-setup-mapping.md) describes the source roles. Cylon requires no hosted tracker labels for these decisions.

## Store domain information

Keep scope, acceptance, and agreement in the plan. Keep assigned outcomes, attempts, and reviews on linked work items.
Store reusable agent guidance in a workspace-scoped Cylon concept. Cite current sources and verify them before use.
For example, store the rule governing migration replay with links to its implementation and tests.
Publish human-facing migration instructions and architectural decisions under `docs/`. Link those documents from relevant concepts.
Follow existing context boundaries when consulting glossaries. Update affected concepts after implementation changes their rules or source locations.
See [knowledge maintenance](../.agents/skills/cylon/cylon-knowledge/SKILL.md).
