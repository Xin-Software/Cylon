namespace Cylon.Application.Contracts.WorkItemRetrospectives;

public enum RetrospectiveStatus
{
    Active,
    Completed,
    Failed
}

public enum RetrospectiveCriterion
{
    TaskDefinition = 1,
    Planning,
    ExecutionApproach,
    ExecutionEfficiency,
    ContextAcquisition,
    KnowledgeUtilisation,
    ToolUtilisation,
    SkillEffectiveness,
    FailureAndRecovery,
    ReviewEffectiveness,
    Outcome
}

public enum RetrospectiveRating
{
    Effective = 1,
    NeedsImprovement,
    Ineffective,
    InsufficientEvidence,
    NotApplicable
}

public sealed record RetrospectiveAssessment(RetrospectiveCriterion Criterion, RetrospectiveRating Rating,
    string Explanation, string[] EvidenceReferences);

public sealed record RetrospectiveEvidenceGap(Guid ExecutionId, string Description);

public sealed record RetrospectiveReport(RetrospectiveAssessment[] Criteria, RetrospectiveEvidenceGap[] MissingEvidence);

public sealed record WorkItemRetrospective(Guid WorkItemId, RetrospectiveStatus Status, DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt, string[] SelectionReasons, RetrospectiveReport? Report,
    CallerAttribution StartAttribution, CallerAttribution? EndAttribution);
