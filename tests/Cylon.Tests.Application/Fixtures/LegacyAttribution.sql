-- Legacy attribution fixture for SQLite schema version 6.
-- This DDL and these JSON payloads are frozen pre-attribution snapshots.
-- Leave actor rows absent to preserve dangling legacy IDs without inventing identities.
PRAGMA foreign_keys = OFF;

CREATE TABLE work_items (
    id TEXT PRIMARY KEY NOT NULL,
    version INTEGER NOT NULL,
    payload TEXT NOT NULL
);
CREATE TABLE work_item_dependencies (
    work_item_id TEXT NOT NULL REFERENCES work_items(id) ON DELETE CASCADE,
    dependency_id TEXT NOT NULL REFERENCES work_items(id),
    PRIMARY KEY (work_item_id, dependency_id)
);
CREATE TABLE audit_entries (
    sequence INTEGER PRIMARY KEY AUTOINCREMENT,
    entry_id TEXT NOT NULL UNIQUE,
    aggregate_type TEXT NOT NULL,
    aggregate_id TEXT NOT NULL,
    aggregate_version INTEGER NOT NULL,
    actor_id TEXT NOT NULL,
    occurred_at TEXT NOT NULL,
    event_type TEXT NOT NULL,
    schema_version INTEGER NOT NULL,
    payload TEXT NOT NULL
);
CREATE TRIGGER audit_entries_no_update BEFORE UPDATE ON audit_entries
BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END;
CREATE TRIGGER audit_entries_no_delete BEFORE DELETE ON audit_entries
BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END;
CREATE TRIGGER audit_entries_no_replace BEFORE INSERT ON audit_entries
WHEN EXISTS (SELECT 1 FROM audit_entries WHERE entry_id = NEW.entry_id OR sequence = NEW.sequence)
BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END;
CREATE TABLE agent_profiles (
    id TEXT PRIMARY KEY NOT NULL,
    version INTEGER NOT NULL,
    payload TEXT NOT NULL
);
CREATE TABLE work_actors (
    id TEXT PRIMARY KEY NOT NULL,
    version INTEGER NOT NULL,
    profile_id TEXT REFERENCES agent_profiles(id),
    payload TEXT NOT NULL
);
CREATE TABLE work_executions (
    id TEXT PRIMARY KEY NOT NULL,
    version INTEGER NOT NULL,
    work_item_id TEXT NOT NULL REFERENCES work_items(id),
    executor_id TEXT NOT NULL REFERENCES work_actors(id),
    attempt_number INTEGER NOT NULL,
    completed INTEGER NOT NULL CHECK (completed IN (0, 1)),
    payload TEXT NOT NULL,
    UNIQUE (work_item_id, attempt_number)
);
CREATE TRIGGER executions_no_completed_update BEFORE UPDATE ON work_executions
WHEN OLD.completed = 1
BEGIN SELECT RAISE(ABORT, 'Completed executions are immutable'); END;
CREATE TRIGGER executions_no_delete BEFORE DELETE ON work_executions
BEGIN SELECT RAISE(ABORT, 'Executions cannot be deleted'); END;
CREATE TRIGGER executions_no_replace BEFORE INSERT ON work_executions
WHEN EXISTS (SELECT 1 FROM work_executions WHERE id = NEW.id
    OR (work_item_id = NEW.work_item_id AND attempt_number = NEW.attempt_number))
BEGIN SELECT RAISE(ABORT, 'Executions cannot be replaced'); END;
CREATE TABLE work_reviews (
    id TEXT PRIMARY KEY NOT NULL,
    version INTEGER NOT NULL CHECK (version = 1),
    work_item_id TEXT NOT NULL REFERENCES work_items(id),
    execution_id TEXT NOT NULL UNIQUE REFERENCES work_executions(id),
    executor_id TEXT NOT NULL REFERENCES work_actors(id),
    reviewer_id TEXT NOT NULL REFERENCES work_actors(id),
    payload TEXT NOT NULL
);
CREATE TRIGGER reviews_no_update BEFORE UPDATE ON work_reviews
BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
CREATE TRIGGER reviews_no_delete BEFORE DELETE ON work_reviews
BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
CREATE TRIGGER reviews_no_replace BEFORE INSERT ON work_reviews
WHEN EXISTS (SELECT 1 FROM work_reviews WHERE id = NEW.id OR execution_id = NEW.execution_id)
BEGIN SELECT RAISE(ABORT, 'Reviews cannot be replaced'); END;
CREATE TABLE knowledge_documents (
    id TEXT PRIMARY KEY NOT NULL,
    reference TEXT NOT NULL UNIQUE,
    kind TEXT NOT NULL,
    markdown TEXT NOT NULL,
    metadata TEXT NOT NULL,
    raw_frontmatter TEXT NOT NULL,
    concept_type TEXT,
    lifecycle TEXT NOT NULL,
    revision INTEGER NOT NULL CHECK (revision > 0),
    created_at TEXT NOT NULL,
    updated_at TEXT,
    content_hash TEXT NOT NULL,
    owner TEXT NOT NULL CHECK (owner IN ('concept', 'source')),
    embedding_state TEXT NOT NULL
);
CREATE TABLE knowledge_revisions (
    document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
    revision INTEGER NOT NULL CHECK (revision > 0),
    reference TEXT NOT NULL,
    markdown TEXT NOT NULL,
    metadata TEXT NOT NULL,
    raw_frontmatter TEXT NOT NULL,
    concept_type TEXT,
    lifecycle TEXT NOT NULL,
    content_hash TEXT NOT NULL,
    actor TEXT NOT NULL,
    changed_at TEXT NOT NULL,
    operation TEXT NOT NULL,
    PRIMARY KEY (document_id, revision)
);
CREATE TABLE knowledge_edges (
    id TEXT PRIMARY KEY NOT NULL,
    from_ref TEXT NOT NULL,
    to_ref TEXT NOT NULL,
    relation TEXT NOT NULL,
    origin TEXT NOT NULL,
    evidence_ref TEXT NOT NULL,
    evidence_revision INTEGER NOT NULL CHECK (evidence_revision > 0),
    evidence_location TEXT,
    context TEXT NOT NULL,
    anchor TEXT,
    original_target TEXT,
    resolved INTEGER NOT NULL CHECK (resolved IN (0, 1)),
    created_at TEXT NOT NULL
);
CREATE TABLE knowledge_source_documents (
    document_id TEXT PRIMARY KEY NOT NULL REFERENCES knowledge_documents(id),
    source_path TEXT NOT NULL UNIQUE,
    source_hash TEXT NOT NULL,
    refreshed_at TEXT NOT NULL,
    state TEXT NOT NULL
);
CREATE TABLE knowledge_aliases (
    old_reference TEXT PRIMARY KEY NOT NULL,
    document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
    created_at TEXT NOT NULL
);
CREATE TABLE knowledge_embeddings (
    document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
    revision INTEGER NOT NULL CHECK (revision > 0),
    model TEXT NOT NULL,
    dimensions INTEGER NOT NULL CHECK (dimensions > 0),
    vector BLOB NOT NULL,
    content_hash TEXT NOT NULL,
    created_at TEXT NOT NULL,
    PRIMARY KEY (document_id, revision, model)
);
CREATE TABLE knowledge_indexing_jobs (
    id TEXT PRIMARY KEY NOT NULL,
    document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
    revision INTEGER NOT NULL CHECK (revision > 0),
    content_hash TEXT NOT NULL,
    state TEXT NOT NULL,
    attempts INTEGER NOT NULL DEFAULT 0,
    error TEXT,
    requested_at TEXT NOT NULL,
    started_at TEXT,
    completed_at TEXT
);
CREATE TABLE knowledge_changes (
    sequence INTEGER PRIMARY KEY AUTOINCREMENT,
    operation TEXT NOT NULL,
    reference TEXT NOT NULL,
    revision INTEGER,
    change_kind TEXT NOT NULL,
    changed_at TEXT NOT NULL
);
CREATE TABLE knowledge_corpus_meta (
    key TEXT PRIMARY KEY NOT NULL,
    value TEXT NOT NULL
);
CREATE VIRTUAL TABLE knowledge_documents_fts USING fts5(
    document_id UNINDEXED, reference, title, description, tags, content, metadata
);
CREATE TABLE knowledge_edge_history (
    history_id INTEGER PRIMARY KEY AUTOINCREMENT,
    edge_id TEXT NOT NULL,
    from_ref TEXT NOT NULL,
    to_ref TEXT NOT NULL,
    relation TEXT NOT NULL,
    origin TEXT NOT NULL,
    evidence_ref TEXT NOT NULL,
    evidence_revision INTEGER NOT NULL CHECK (evidence_revision > 0),
    evidence_location TEXT,
    context TEXT NOT NULL,
    anchor TEXT,
    original_target TEXT,
    resolved INTEGER NOT NULL CHECK (resolved IN (0, 1)),
    created_at TEXT NOT NULL,
    archived_at TEXT NOT NULL
);
CREATE INDEX knowledge_edge_history_evidence
    ON knowledge_edge_history(evidence_ref, evidence_revision);
CREATE INDEX knowledge_edges_from ON knowledge_edges(from_ref, relation);
CREATE INDEX knowledge_edges_to ON knowledge_edges(to_ref, relation);
CREATE INDEX knowledge_jobs_state ON knowledge_indexing_jobs(state, requested_at);
CREATE INDEX knowledge_changes_reference ON knowledge_changes(reference, sequence);
CREATE TABLE plans (
    id TEXT PRIMARY KEY NOT NULL,
    version INTEGER NOT NULL,
    payload TEXT NOT NULL
);

INSERT INTO knowledge_documents
    (id, reference, kind, markdown, metadata, raw_frontmatter, concept_type, lifecycle, revision,
     created_at, updated_at, content_hash, owner, embedding_state)
VALUES
    ('60000000-0000-4000-8000-000000000001', 'concept:legacy-migration', 'concept',
     '# Legacy migration history', '{}', '', 'note', 'stable', 2,
     '2026-11-06T09:00:00+00:00', '2026-11-06T10:00:00+00:00', 'legacy-hash',
     'concept', 'pending');

INSERT INTO knowledge_revisions
    (document_id, revision, reference, markdown, metadata, raw_frontmatter, concept_type, lifecycle,
     content_hash, actor, changed_at, operation)
VALUES
    ('60000000-0000-4000-8000-000000000001', 1, 'concept:legacy-migration',
     '# Legacy migration history', '{}', '', 'note', 'stable', 'legacy-hash',
     'legacy-knowledge-actor:unresolved', '2026-11-06T09:00:00+00:00', 'created');

PRAGMA user_version = 6;

INSERT INTO plans (id, version, payload) VALUES
(
    '10000000-0000-4000-8000-000000000001',
    7,
    '{"Id":{"Value":"10000000-0000-4000-8000-000000000001"},"Title":"Legacy agreed plan","Body":"Preserve this agreement.","Checklist":[],"Status":20,"Version":7,"Revision":4,"AgreedRevision":4,"AgreedBy":{"Value":"11000000-0000-4000-8000-000000000001"},"AgreedAt":"2026-11-07T10:00:00+00:00","CreatedAt":"2026-11-07T09:00:00+00:00","UpdatedAt":"2026-11-07T10:00:00+00:00"}'
);

INSERT INTO work_items (id, version, payload) VALUES
(
    '20000000-0000-4000-8000-000000000001',
    4,
    '{"Id":{"Value":"20000000-0000-4000-8000-000000000001"},"ParentId":null,"Title":"Active legacy attempt","Description":"Keep the current attempt readable.","Version":4,"Status":30,"Kind":40,"Dependencies":[],"VerificationCriteria":[{"Id":{"Value":"21000000-0000-4000-8000-000000000001"},"Description":"The active attempt stays pending.","VerificationMethod":20,"VerificationHint":"Check the current execution."}],"CreatedAt":"2026-11-07T09:10:00+00:00","UpdatedAt":"2026-11-07T10:10:00+00:00","CurrentExecutionId":{"Value":"30000000-0000-4000-8000-000000000001"},"AttemptCount":3}'
),
(
    '20000000-0000-4000-8000-000000000002',
    5,
    '{"Id":{"Value":"20000000-0000-4000-8000-000000000002"},"ParentId":null,"Title":"Awaiting legacy review","Description":"Keep the review basis readable.","Version":5,"Status":50,"Kind":40,"Dependencies":[],"VerificationCriteria":[{"Id":{"Value":"21000000-0000-4000-8000-000000000002"},"Description":"The review criterion remains available.","VerificationMethod":10,"VerificationHint":"Inspect the saved criterion."}],"CreatedAt":"2026-11-07T09:20:00+00:00","UpdatedAt":"2026-11-07T10:20:00+00:00","CurrentExecutionId":{"Value":"30000000-0000-4000-8000-000000000002"},"AttemptCount":1}'
),
(
    '20000000-0000-4000-8000-000000000003',
    8,
    '{"Id":{"Value":"20000000-0000-4000-8000-000000000003"},"ParentId":null,"Title":"Historically self-reviewed work","Description":"Preserve the recorded self-review claim.","Version":8,"Status":80,"Kind":40,"Dependencies":[],"VerificationCriteria":[{"Id":{"Value":"21000000-0000-4000-8000-000000000003"},"Description":"The historical criterion passed.","VerificationMethod":20,"VerificationHint":"Retain this review snapshot."}],"CreatedAt":"2026-11-07T09:30:00+00:00","UpdatedAt":"2026-11-07T10:40:00+00:00","CurrentExecutionId":null,"AttemptCount":2}'
);

INSERT INTO work_executions
    (id, version, work_item_id, executor_id, attempt_number, completed, payload)
VALUES
(
    '30000000-0000-4000-8000-000000000001',
    1,
    '20000000-0000-4000-8000-000000000001',
    '12000000-0000-4000-8000-000000000001',
    3,
    0,
    '{"Id":{"Value":"30000000-0000-4000-8000-000000000001"},"WorkItemId":{"Value":"20000000-0000-4000-8000-000000000001"},"ExecutorId":{"Value":"12000000-0000-4000-8000-000000000001"},"ExecutorKind":20,"AttemptNumber":3,"Provider":"legacy-provider","Model":"legacy-model","Version":1,"StartedAt":"2026-11-07T10:10:00+00:00","CompletedAt":null,"Outcome":null,"Summary":null}'
),
(
    '30000000-0000-4000-8000-000000000002',
    2,
    '20000000-0000-4000-8000-000000000002',
    '12000000-0000-4000-8000-000000000002',
    1,
    1,
    '{"Id":{"Value":"30000000-0000-4000-8000-000000000002"},"WorkItemId":{"Value":"20000000-0000-4000-8000-000000000002"},"ExecutorId":{"Value":"12000000-0000-4000-8000-000000000002"},"ExecutorKind":20,"AttemptNumber":1,"Provider":"legacy-provider","Model":"legacy-review-model","Version":2,"StartedAt":"2026-11-07T10:15:00+00:00","CompletedAt":"2026-11-07T10:20:00+00:00","Outcome":10,"Summary":"Completed and awaiting review."}'
),
(
    '30000000-0000-4000-8000-000000000003',
    2,
    '20000000-0000-4000-8000-000000000003',
    '12000000-0000-4000-8000-000000000003',
    2,
    1,
    '{"Id":{"Value":"30000000-0000-4000-8000-000000000003"},"WorkItemId":{"Value":"20000000-0000-4000-8000-000000000003"},"ExecutorId":{"Value":"12000000-0000-4000-8000-000000000003"},"ExecutorKind":10,"AttemptNumber":2,"Provider":null,"Model":null,"Version":2,"StartedAt":"2026-11-07T10:30:00+00:00","CompletedAt":"2026-11-07T10:35:00+00:00","Outcome":10,"Summary":"Historical human attempt."}'
);

INSERT INTO work_reviews
    (id, version, work_item_id, execution_id, executor_id, reviewer_id, payload)
VALUES
(
    '40000000-0000-4000-8000-000000000001',
    1,
    '20000000-0000-4000-8000-000000000003',
    '30000000-0000-4000-8000-000000000003',
    '12000000-0000-4000-8000-000000000003',
    '12000000-0000-4000-8000-000000000003',
    '{"Id":{"Value":"40000000-0000-4000-8000-000000000001"},"WorkItemId":{"Value":"20000000-0000-4000-8000-000000000003"},"ExecutionId":{"Value":"30000000-0000-4000-8000-000000000003"},"ExecutorId":{"Value":"12000000-0000-4000-8000-000000000003"},"ReviewerId":{"Value":"12000000-0000-4000-8000-000000000003"},"IsSelfReview":true,"ExecutionOutcome":10,"Verdict":10,"CriterionResults":[{"CriterionId":{"Value":"21000000-0000-4000-8000-000000000003"},"Description":"The historical criterion passed.","VerificationMethod":20,"VerificationHint":"Retain this review snapshot.","Passed":true}],"Cause":null,"Recommendation":null,"RecoveryDecision":null,"RecoveryReason":null,"Version":1,"ReviewedAt":"2026-11-07T10:40:00+00:00","RecoveryChildIds":[]}'
);

INSERT INTO audit_entries
    (entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id, occurred_at, event_type, schema_version, payload)
VALUES
(
    '50000000-0000-4000-8000-000000000001',
    'Plan',
    '10000000-0000-4000-8000-000000000001',
    7,
    '11000000-0000-4000-8000-000000000001',
    '2026-11-07T10:00:00.0000000+00:00',
    'Cylon.Domain.Plans.PlanAgreed',
    1,
    '{"AggregateId":"10000000-0000-4000-8000-000000000001","AggregateType":"Plan","ActorId":{"Value":"11000000-0000-4000-8000-000000000001"},"Version":7,"OccurredAtUtc":"2026-11-07T10:00:00+00:00","PlanId":{"Value":"10000000-0000-4000-8000-000000000001"},"OldStatus":10,"NewStatus":20,"PreviousAgreedRevision":null,"PreviousAgreedBy":null,"PreviousAgreedAt":null,"AgreedRevision":4,"AgreedBy":{"Value":"11000000-0000-4000-8000-000000000001"},"AgreedAt":"2026-11-07T10:00:00+00:00"}'
),
(
    '50000000-0000-4000-8000-000000000002',
    'WorkExecution',
    '30000000-0000-4000-8000-000000000001',
    1,
    '12000000-0000-4000-8000-000000000001',
    '2026-11-07T10:10:00.0000000+00:00',
    'Cylon.Domain.WorkExecutions.WorkExecutionStarted',
    1,
    '{"AggregateId":"30000000-0000-4000-8000-000000000001","AggregateType":"WorkExecution","ActorId":{"Value":"12000000-0000-4000-8000-000000000001"},"Version":1,"OccurredAtUtc":"2026-11-07T10:10:00+00:00","WorkItemId":{"Value":"20000000-0000-4000-8000-000000000001"},"ExecutorId":{"Value":"12000000-0000-4000-8000-000000000001"},"ExecutorKind":20,"AttemptNumber":3,"Provider":"legacy-provider","Model":"legacy-model","StartedAt":"2026-11-07T10:10:00+00:00"}'
),
(
    '50000000-0000-4000-8000-000000000003',
    'WorkReview',
    '40000000-0000-4000-8000-000000000001',
    1,
    '12000000-0000-4000-8000-000000000003',
    '2026-11-07T10:40:00.0000000+00:00',
    'Cylon.Domain.WorkReviews.WorkReviewRecorded',
    1,
    '{"AggregateId":"40000000-0000-4000-8000-000000000001","AggregateType":"WorkReview","ActorId":{"Value":"12000000-0000-4000-8000-000000000003"},"Version":1,"OccurredAtUtc":"2026-11-07T10:40:00+00:00","WorkItemId":{"Value":"20000000-0000-4000-8000-000000000003"},"ExecutionId":{"Value":"30000000-0000-4000-8000-000000000003"},"ExecutorId":{"Value":"12000000-0000-4000-8000-000000000003"},"ReviewerId":{"Value":"12000000-0000-4000-8000-000000000003"},"IsSelfReview":true,"ExecutionOutcome":10,"Verdict":10,"CriterionResults":[{"CriterionId":{"Value":"21000000-0000-4000-8000-000000000003"},"Description":"The historical criterion passed.","VerificationMethod":20,"VerificationHint":"Retain this review snapshot.","Passed":true}],"Cause":null,"Recommendation":null,"RecoveryDecision":null,"RecoveryReason":null,"RecoveryChildIds":[],"ReviewedAt":"2026-11-07T10:40:00+00:00"}'
);
