using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Plans;

public class PlanLifecycleTests
{
    private static readonly WorkActorId HumanId = ActorId(10);
    private static readonly MutationContext Context = new(
        HumanId, new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Agree_ReagreeAndWithdraw_RecordAgreementAndClearCurrentFields()
    {
        var plan = NewPlan();
        var human = Human(HumanId);

        var agreed = plan.Agree(1, human, Context).ToValueOrThrow();
        var agreementEvent = Assert.IsType<PlanAgreed>(Assert.Single(agreed.Item2));
        Assert.Equal(PlanStatus.Agreed, plan.Status);
        Assert.Equal(1, plan.AgreedRevision);
        Assert.Equal(human.Id, plan.AgreedBy);
        Assert.Equal(Context.Now, plan.AgreedAt);
        Assert.Equal(1, plan.Revision);
        Assert.Equal(2, plan.Version);
        Assert.Equal(PlanStatus.Draft, agreementEvent.OldStatus);
        Assert.Equal(PlanStatus.Agreed, agreementEvent.NewStatus);
        Assert.Equal(plan.Id, agreementEvent.PlanId);
        Assert.Equal(2, agreementEvent.Version);
        Assert.Equal(human.Id, agreementEvent.ActorId);
        Assert.Equal(Context.Now, agreementEvent.OccurredAtUtc);
        Assert.Equal(1, agreementEvent.AgreedRevision);
        Assert.Equal(human.Id, agreementEvent.AgreedBy);
        Assert.Equal(Context.Now, agreementEvent.AgreedAt);

        var unchanged = plan.Agree(1, human, Context).ToValueOrThrow();
        Assert.Empty(unchanged.Item2);
        Assert.Equal(2, plan.Version);
        Assert.Equal(Context.Now, plan.UpdatedAt);

        var editContext = Context with { Now = Context.Now.AddMinutes(1) };
        plan.SetBody(1, "Changed after agreement", editContext).ToValueOrThrow();
        Assert.Equal(PlanStatus.Agreed, plan.Status);
        Assert.Equal(1, plan.AgreedRevision);
        Assert.Equal(2, plan.Revision);

        var reAgreed = plan.Agree(2, human, editContext with { Now = editContext.Now.AddMinutes(1) })
            .ToValueOrThrow();
        Assert.Equal(2, Assert.IsType<PlanAgreed>(Assert.Single(reAgreed.Item2)).AgreedRevision);
        Assert.Equal(2, plan.AgreedRevision);

        var withdrawn = plan.WithdrawAgreement(2, human, editContext with { Now = editContext.Now.AddMinutes(2) })
            .ToValueOrThrow();
        var withdrawalEvent = Assert.IsType<PlanAgreementWithdrawn>(Assert.Single(withdrawn.Item2));
        Assert.Equal(PlanStatus.Draft, plan.Status);
        Assert.Null(plan.AgreedRevision);
        Assert.Null(plan.AgreedBy);
        Assert.Null(plan.AgreedAt);
        Assert.Equal(2, withdrawalEvent.PreviousAgreedRevision);
        Assert.Equal(human.Id, withdrawalEvent.PreviousAgreedBy);
        Assert.Equal(Context.Now.AddMinutes(2), withdrawalEvent.PreviousAgreedAt);
        Assert.Equal(PlanStatus.Agreed, withdrawalEvent.OldStatus);
        Assert.Equal(PlanStatus.Draft, withdrawalEvent.NewStatus);
        Assert.Equal(plan.Id, withdrawalEvent.PlanId);
        Assert.Equal(plan.Version, withdrawalEvent.Version);
        Assert.Equal(Context.ActorId, withdrawalEvent.ActorId);
        Assert.Equal(editContext.Now.AddMinutes(2), withdrawalEvent.OccurredAtUtc);
        Assert.Equal(2, plan.Revision);
    }

    [Fact]
    public void CloseAndAbandon_AreAllowedWithoutChecklistCompletion()
    {
        var closed = NewPlan([PlanChecklistItem.New(ChecklistId(1), "Unchecked", false).ToValueOrThrow()]);
        var closeEvent = Assert.IsType<PlanClosed>(
            Assert.Single(closed.Close(1, Context).ToValueOrThrow().Item2));
        Assert.Equal(PlanStatus.Closed, closed.Status);
        Assert.Equal(PlanStatus.Draft, closeEvent.OldStatus);
        Assert.Equal(PlanStatus.Closed, closeEvent.NewStatus);

        var abandoned = NewPlan();
        abandoned.Agree(1, Human(HumanId), Context).ToValueOrThrow();
        var abandonEvent = Assert.IsType<PlanAbandoned>(
            Assert.Single(abandoned.Abandon(1, Context with { Now = Context.Now.AddMinutes(1) })
                .ToValueOrThrow().Item2));
        Assert.Equal(PlanStatus.Abandoned, abandoned.Status);
        Assert.Equal(1, abandoned.AgreedRevision);
        Assert.Equal(PlanStatus.Agreed, abandonEvent.OldStatus);
        Assert.Equal(HumanId, abandonEvent.AgreedBy);

        var closedAgreement = NewPlan();
        closedAgreement.Agree(1, Human(HumanId), Context).ToValueOrThrow();
        Assert.True(closedAgreement.Close(1, Context with { Now = Context.Now.AddMinutes(1) }).IsSuccess);

        var abandonedDraft = NewPlan();
        Assert.True(abandonedDraft.Abandon(1, Context).IsSuccess);
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void CallerClaims_CanRecordAndWithdrawAgreementWithoutActorRecords(AttributionKind kind)
    {
        var plan = NewPlan();
        var attribution = CallerAttribution.CreateCaller(kind, "decision caller").ToValueOrThrow();
        var agreeContext = MutationContext.ForCaller(attribution, Context.Now);

        var agreed = plan.Agree(1, agreeContext).ToValueOrThrow();
        var agreementEvent = Assert.IsType<PlanAgreed>(Assert.Single(agreed.Item2));
        Assert.Equal(PlanStatus.Agreed, plan.Status);
        Assert.Equal(1, plan.AgreedRevision);
        Assert.Null(plan.AgreedBy);
        Assert.Equal(attribution, plan.AgreementAttribution);
        Assert.Equal(attribution, agreementEvent.Attribution);
        Assert.Null(agreementEvent.ActorId);
        Assert.Null(agreementEvent.AgreedBy);
        Assert.Equal(Context.Now, agreementEvent.OccurredAtUtc);

        plan.SetBody(1, "Changed after agreement", Context with { Now = Context.Now.AddMinutes(1) })
            .ToValueOrThrow();
        Assert.Equal(1, plan.AgreedRevision);
        Assert.Equal(attribution, plan.AgreementAttribution);

        var withdrawn = plan.WithdrawAgreement(
            2, MutationContext.ForCaller(attribution, Context.Now.AddMinutes(2))).ToValueOrThrow();
        var withdrawalEvent = Assert.IsType<PlanAgreementWithdrawn>(Assert.Single(withdrawn.Item2));
        Assert.Equal(PlanStatus.Draft, plan.Status);
        Assert.Null(plan.AgreedRevision);
        Assert.Null(plan.AgreedBy);
        Assert.Null(plan.AgreedAt);
        Assert.Null(plan.AgreementAttribution);
        Assert.Null(withdrawalEvent.PreviousAgreedBy);
        Assert.Equal(attribution, withdrawalEvent.Attribution);
        Assert.Null(withdrawalEvent.ActorId);
        Assert.Equal(Context.Now.AddMinutes(2), withdrawalEvent.OccurredAtUtc);
        Assert.Equal(2, plan.Version);
    }

    [Fact]
    public void TerminalPlans_RejectEveryMutationBeforeNoOpHandling()
    {
        var plan = NewPlan();
        plan.Close(1, Context).ToValueOrThrow();
        var before = JsonSerializer.Serialize(plan);
        var human = Human(HumanId);

        Assert.True(plan.SetTitle(1, plan.Title, Context).IsFailure);
        Assert.True(plan.SetBody(1, plan.Body, Context).IsFailure);
        Assert.True(plan.AddChecklistItem(1, ChecklistId(1), "Item", Context).IsFailure);
        Assert.True(plan.EditChecklistItem(1, ChecklistId(2), "Missing", Context).IsFailure);
        Assert.True(plan.RemoveChecklistItem(1, ChecklistId(2), Context).IsFailure);
        Assert.True(plan.ReorderChecklist(1, [], Context).IsFailure);
        Assert.True(plan.SetChecklistItemChecked(1, ChecklistId(2), false, Context).IsFailure);
        Assert.True(plan.Agree(1, human, Context).IsFailure);
        Assert.True(plan.WithdrawAgreement(1, human, Context).IsFailure);
        Assert.True(plan.Close(1, Context).IsFailure);
        Assert.True(plan.Abandon(1, Context).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }

    [Fact]
    public void CallerDecisions_RejectStaleRevisionsBackwardsTimeAndTerminalPlans()
    {
        var plan = NewPlan();
        var caller = CallerContext(AttributionKind.Agent);
        var before = JsonSerializer.Serialize(plan);

        Assert.True(plan.Agree(2, caller).IsFailure);
        Assert.True(plan.Agree(1, caller with { Now = plan.CreatedAt.AddTicks(-1) }).IsFailure);
        Assert.True(plan.WithdrawAgreement(1, caller).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(plan));

        plan.Agree(1, caller).ToValueOrThrow();
        Assert.True(plan.WithdrawAgreement(2, caller with { Now = Context.Now.AddMinutes(1) }).IsFailure);
        plan.Close(1, Context with { Now = Context.Now.AddMinutes(1) }).ToValueOrThrow();
        Assert.True(plan.WithdrawAgreement(1, caller with { Now = Context.Now.AddMinutes(2) }).IsFailure);
        Assert.Equal(PlanStatus.Closed, plan.Status);

        var terminalDraft = NewPlan();
        terminalDraft.Close(1, Context).ToValueOrThrow();
        Assert.True(terminalDraft.Agree(1, caller with { Now = Context.Now.AddMinutes(1) }).IsFailure);
    }

    private static Plan NewPlan(PlanChecklistItem[]? checklist = null) =>
        Plan.New(new PlanId(Guid.Parse("00000000-0000-0000-0000-000000000100")),
            "Title", "", checklist ?? [], PlanStatus.Draft, 1, 1,
            null, null, null, Context.Now.AddDays(-1), null).ToValueOrThrow();

    private static WorkActor Human(WorkActorId id) =>
        WorkActor.New(id, WorkActorKind.Human, "Human", null, 1, true).ToValueOrThrow();

    private static MutationContext CallerContext(AttributionKind kind, DateTimeOffset? now = null) =>
        MutationContext.ForCaller(
            CallerAttribution.CreateCaller(kind, "decision caller").ToValueOrThrow(),
            now ?? Context.Now);

    private static WorkActorId ActorId(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value:000000000000}"));

    private static PlanChecklistItemId ChecklistId(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value + 100:000000000000}"));
}
