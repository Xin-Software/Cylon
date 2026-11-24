# Domain write boundaries

| Root | Owned domain entities | Write contract |
| --- | --- | --- |
| AgentProfile | | `IStore<AgentProfile, AgentProfileId>` |
| Plan | PlanChecklistItem | `IStore<Plan, PlanId>` |
| WorkActor | | `IStore<WorkActor, WorkActorId>` |
| WorkExecution | | `IStore<WorkExecution, WorkExecutionId>` |
| WorkItem | VerificationCriterion | `IStore<WorkItem, WorkItemId>` and `IWorkItemHierarchyStore` |
| WorkReview | | `IStore<WorkReview, WorkReviewId>` |
| KnowledgeDocument | KnowledgeAlias and KnowledgeRelationship | `IKnowledgeCorpusStore` |

IDs, values, events, validators, and operation input types support these objects.
A review criterion result captures evidence from a verification criterion.
Its criterion ID refers to the original entity.

The hierarchy contract validates the complete proposed set of work items.
It writes the roots and their dependency rows in one transaction.

The knowledge corpus store exposes only `AddAsync`, `LoadAsync`, and `SaveAsync`.
Queries use `IKnowledgeReader`.
The source concept produces typed authored relationship changes.
The store checks the expected source revision, target, and current edge inside the save transaction.
The store writes the document revision and aliases in that transaction.
The projection writer updates edges, edge history, search entries, and indexing jobs in the same transaction.
The workspace event writer also captures the outbox entry in that transaction.

Workspace replay and local source synchronization use separate modules.
Those modules reuse the projection writer with their existing transaction.
They apply stored snapshots and maintain local source projections.
Review records and indexing jobs use dedicated stores.

Retrospective writes maintain scheduling and delivery records.
Model routing settings have a separate configuration store.
Those records support the application or persistence layer.

Architecture tests check the generic store constraint and persistence boundary signatures.
They check entity parameters, entity IDs on unit-result operations, and direct EF entity sets.
Review SQL and projection updates against this inventory.
Behavior tests cover writes that use SQL and persistence records.
