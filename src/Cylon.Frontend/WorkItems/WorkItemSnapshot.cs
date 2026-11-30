using System.Net;
using System.Text.Json;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.Api;

namespace Cylon.Frontend.WorkItems;

public sealed class WorkItemSnapshot(CylonApiClient api)
{
    private readonly LatestRequest _loads = new();
    private long _revision;
    private readonly Dictionary<Guid, (long Revision, WorkItemReadModel Item)> _changes = [];
    public IReadOnlyList<WorkItemReadModel> Items { get; private set; } = [];
    public IReadOnlyList<PlanReadModel> Plans { get; private set; } = [];
    public IReadOnlyDictionary<Guid, string> PlanTitles { get; private set; } = new Dictionary<Guid, string>();

    public async Task<FullLoadResult> LoadAsync(Guid? selectedId)
    {
        var request = _loads.Begin();
        var revision = _revision;
        try
        {
            var items = (await api.ListAllWorkItemsAsync(null, null)).Items;
            var plans = (await api.ListAllPlansAsync()).Items;
            var titles = plans.ToDictionary(plan => plan.Id, plan => plan.Title);
            if (items.Any(item => item.PlanId is { } id && !titles.ContainsKey(id)))
                throw new InvalidOperationException("The API did not return plan details for every linked work item. Please retry.");
            var selected = items.FirstOrDefault(item => item.Id == selectedId);
            var missing = false;
            if (selected is null && selectedId is { } id)
            {
                try { selected = (await api.GetWorkItemAsync(id)).Value; }
                catch (CylonApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { missing = true; }
            }
            var applied = _loads.TryApply(request, () =>
            {
                Items = items.Concat(_changes.Values.Where(change => change.Revision > revision).Select(change => change.Item))
                    .GroupBy(item => item.Id).Select(group => group.OrderByDescending(item => item.Version).First()).ToArray();
                RelatedItems = Items;
                RelatedItemsLoaded = true;
                Plans = Plans.Concat(plans).GroupBy(plan => plan.Id)
                    .Select(group => group.OrderByDescending(plan => plan.Version).First()).ToArray();
                PlanTitles = PlanTitles.Concat(Plans.Select(plan => new KeyValuePair<Guid, string>(plan.Id, plan.Title)))
                    .GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value);
            });
            return new(applied, selected, missing, null);
        }
        catch (Exception exception) when (IsLoadFailure(exception))
        {
            var applied = _loads.TryApply(request, () => { });
            return new(applied, null, false, applied ? exception : null);
        }
    }

    public IReadOnlyList<WorkItemReadModel> RelatedItems { get; private set; } = [];
    public bool RelatedItemsLoaded { get; private set; }

    public async Task<Exception?> EnsureRelatedItemsAsync()
    {
        if (RelatedItemsLoaded) return null;
        try
        {
            RelatedItems = (await api.ListAllWorkItemsAsync(null, null)).Items;
            RelatedItemsLoaded = true;
            return null;
        }
        catch (Exception exception) when (IsLoadFailure(exception)) { return exception; }
    }

    public async Task<TargetedRefreshResult> RefreshAsync(IEnumerable<Guid> ids, Action<WorkItemReadModel>? onApplied = null)
    {
        Exception? failure = null;
        var applied = 0;
        foreach (var id in ids.Distinct())
        {
            WorkItemReadModel item;
            try
            {
                item = (await api.GetWorkItemAsync(id)).Value;
                if (item.PlanId is { } planId && !PlanTitles.ContainsKey(planId))
                    UpdatePlan((await api.GetPlanAsync(planId)).Value);
                var existing = Items.FirstOrDefault(candidate => candidate.Id == id);
                if (existing is not null && existing.Version > item.Version) continue;
                ApplyTargeted(item);
                RelatedItems = Items;
                RelatedItemsLoaded = true;
                applied++;
            }
            catch (Exception exception) when (IsLoadFailure(exception))
            {
                failure ??= exception;
                continue;
            }
            onApplied?.Invoke(item);
        }
        return new(applied, failure);
    }

    private static bool IsLoadFailure(Exception exception) => exception is CylonApiException or HttpRequestException
        or InvalidOperationException or JsonException or OperationCanceledException;

    private void ApplyTargeted(WorkItemReadModel item)
    {
        _changes[item.Id] = (++_revision, item);
        Items = Items.Any(candidate => candidate.Id == item.Id)
            ? Items.Select(candidate => candidate.Id == item.Id ? item : candidate).ToArray()
            : Items.Append(item).ToArray();
    }

    public void UpdateEditedPlan(PlanReadModel plan)
    {
        if (Plans.FirstOrDefault(candidate => candidate.Id == plan.Id) is { } existing && existing.Version > plan.Version)
            return;
        Plans = Plans.Select(candidate => candidate.Id == plan.Id ? plan : candidate).ToArray();
        PlanTitles = new Dictionary<Guid, string>(PlanTitles) { [plan.Id] = plan.Title };
    }

    public async Task<Exception?> RefreshPlansAsync(IEnumerable<Guid> ids)
    {
        Exception? failure = null;
        foreach (var id in ids.Distinct())
        {
            try { UpdatePlan((await api.GetPlanAsync(id)).Value); }
            catch (Exception exception) when (IsLoadFailure(exception)) { failure ??= exception; }
        }
        return failure;
    }

    private void UpdatePlan(PlanReadModel plan)
    {
        if (Plans.FirstOrDefault(candidate => candidate.Id == plan.Id) is { } existing && existing.Version > plan.Version)
            return;
        Plans = Plans.Any(candidate => candidate.Id == plan.Id)
            ? Plans.Select(candidate => candidate.Id == plan.Id ? plan : candidate).ToArray()
            : Plans.Append(plan).ToArray();
        PlanTitles = new Dictionary<Guid, string>(PlanTitles) { [plan.Id] = plan.Title };
    }
}

public sealed record FullLoadResult(bool Applied, WorkItemReadModel? SelectedItem, bool SelectionMissing, Exception? Error);

public sealed record TargetedRefreshResult(int AppliedCount, Exception? Error);
