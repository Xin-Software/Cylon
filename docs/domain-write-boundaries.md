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

The knowledge corpus accepts a document for concept creation, updates, moves, and relationship changes.
A relationship change advances the source document revision.
The corpus writes knowledge rows and its outbox entries in one transaction.
The domain alias and relationship types have no independent write contract.

Other knowledge writes maintain source projections, review records, indexing state, and event replay state.
Retrospective writes maintain scheduling and delivery records.
Model routing settings have a separate configuration store.
Those records support the application or persistence layer.

Architecture tests check the generic store constraint and persistence boundary signatures.
They check entity parameters, entity IDs on unit-result operations, and direct EF entity sets.
Review SQL and projection updates against this inventory.
Behavior tests cover writes that use SQL and persistence records.
