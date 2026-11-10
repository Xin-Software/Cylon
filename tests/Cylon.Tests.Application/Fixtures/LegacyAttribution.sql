-- Legacy attribution fixture for SQLite schema version 6.
-- These JSON payloads are frozen pre-attribution snapshots, not current serializer output.
-- Leave actor rows absent to preserve dangling legacy IDs without inventing identities.
PRAGMA foreign_keys = OFF;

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
