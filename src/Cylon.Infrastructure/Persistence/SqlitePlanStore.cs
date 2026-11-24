using System.Runtime.CompilerServices;
using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Microsoft.EntityFrameworkCore;
using Cylon.Infrastructure.Persistence.Models;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqlitePlanStore(SqliteTransaction transaction) : IStore<Plan, PlanId>
{
    private readonly ConditionalWeakTable<Plan, Provenance> _loaded = new();

    public Result<Unit> Add(Plan plan)
    {
        if (!transaction.IsActive)
            return Error.Validation("Plan writes require an active unit of work.").ToFailureResult<Unit>();
        if (plan.Version != 1 || plan.Revision != 1 || plan.Status != PlanStatus.Draft)
            return Error.Validation("A new plan must have its initial state.").ToFailureResult<Unit>();
        if (transaction.Context.Plans.AsNoTracking().Any(model => model.Id == plan.Id.Value.ToString()))
            return Error.Business("The plan already exists.").ToFailureResult<Unit>();
        var payload = Serialize(plan);
        _ = Deserialize(payload);
        transaction.Context.Plans.Add(new PlanModel
        {
            Id = plan.Id.Value.ToString(),
            Version = plan.Version,
            Payload = payload
        });
        transaction.Context.SaveChanges();
        return Result<Unit>.Success();
    }

    public Task<Result<Plan>> LoadAsync(PlanId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var model = transaction.Context.Plans.AsNoTracking()
            .SingleOrDefault(plan => plan.Id == id.Value.ToString());
        if (model is null)
            return Task.FromResult(Error.NotFound(nameof(Plan), id.Value.ToString()).ToFailureResult<Plan>());
        var plan = Deserialize(model.Payload);
        if (plan.Id != id || plan.Version != model.Version)
            throw new InvalidOperationException("The stored plan identity or version is invalid.");
        _loaded.Add(plan, new Provenance(model.Payload, model.Version));
        return Task.FromResult(plan.ToResult());
    }

    public Task<Result<Unit>> SaveAsync(Plan plan, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive || !_loaded.TryGetValue(plan, out var provenance))
            return Task.FromResult(Error.Validation("Save requires an active unit of work and a loaded plan.")
                .ToFailureResult<Unit>());
        var expectedPayload = transaction.SavedSnapshot(provenance, provenance.Payload);
        var current = transaction.Context.Plans.AsNoTracking()
            .SingleOrDefault(model => model.Id == plan.Id.Value.ToString());
        if (current is null)
            return Task.FromResult(new ConcurrencyError("The plan changed after it was loaded.")
                .ToFailureResult<Unit>());
        if (current.Version != provenance.Version || current.Payload != expectedPayload)
            return Task.FromResult(new ConcurrencyError("The plan changed after it was loaded.")
                .ToFailureResult<Unit>());
        var payload = Serialize(plan);
        if (payload == expectedPayload)
            return Task.FromResult(Result<Unit>.Success());
        if (provenance.Version == int.MaxValue || plan.Version != provenance.Version + 1)
            return Task.FromResult(Error.Validation("A changed plan must increase its version once.")
                .ToFailureResult<Unit>());
        _ = Deserialize(payload);
        var updated = transaction.Context.Plans
            .Where(model => model.Id == plan.Id.Value.ToString()
                && model.Version == provenance.Version && model.Payload == expectedPayload)
            .ExecuteUpdate(setters => setters
                .SetProperty(model => model.Version, plan.Version)
                .SetProperty(model => model.Payload, payload));
        if (updated != 1)
            return Task.FromResult(new ConcurrencyError("The plan changed after it was loaded.")
                .ToFailureResult<Unit>());
        transaction.SetSavedSnapshot(provenance, payload);
        return Task.FromResult(Result<Unit>.Success());
    }

    internal static Plan Deserialize(string payload)
    {
        var snapshot = JsonSerializer.Deserialize<PlanSnapshot>(payload)
            ?? throw new InvalidOperationException("The stored plan is invalid.");
        var agreementAttribution = snapshot.AgreementAttribution is { } storedAttribution
            ? CallerAttribution.CreateCaller(storedAttribution.Kind, storedAttribution.Label).Value
                ?? throw new InvalidOperationException("The stored plan attribution is invalid.")
            : null;
        if (snapshot.Checklist is null)
            throw new InvalidOperationException("The stored plan checklist is missing.");
        var checklist = Array.ConvertAll(snapshot.Checklist, item =>
            item is not null && PlanChecklistItem.New(item.Id, item.Text, item.IsChecked).IsSuccessGetValue(out var entry)
                ? entry
                : throw new InvalidOperationException("A stored plan checklist item is invalid."));
        var result = Plan.New(snapshot.Id, snapshot.Title, snapshot.Body, checklist,
            snapshot.Status, snapshot.Version, snapshot.Revision, snapshot.AgreedRevision,
            snapshot.AgreedBy, snapshot.AgreedAt, snapshot.CreatedAt, snapshot.UpdatedAt,
            agreementAttribution);
        return result.Value ?? throw new InvalidOperationException("The stored plan is invalid.");
    }

    private static string Serialize(Plan plan) => JsonSerializer.Serialize(new PlanSnapshot(
        plan.Id, plan.Title, plan.Body,
        Array.ConvertAll(plan.Checklist, item => new ChecklistItemSnapshot(item.Id, item.Text, item.IsChecked)),
        plan.Status, plan.Version, plan.Revision,
        plan.AgreedRevision, plan.AgreedBy, plan.AgreedAt, plan.CreatedAt, plan.UpdatedAt,
        plan.AgreementAttribution is { } attribution
            ? new AttributionSnapshot(attribution.Kind, attribution.Label)
            : null));

    private sealed record Provenance(string Payload, int Version);

    private sealed record AttributionSnapshot(AttributionKind Kind, string? Label);

    private sealed record ChecklistItemSnapshot(PlanChecklistItemId Id, string Text, bool IsChecked);

    private sealed record PlanSnapshot(
        PlanId Id,
        string Title,
        string Body,
        ChecklistItemSnapshot[] Checklist,
        PlanStatus Status,
        int Version,
        int Revision,
        int? AgreedRevision,
        WorkActorId? AgreedBy,
        DateTimeOffset? AgreedAt,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        AttributionSnapshot? AgreementAttribution = null);
}
