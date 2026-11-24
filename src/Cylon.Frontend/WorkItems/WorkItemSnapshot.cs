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
                Plans = Plans.Concat(plans).GroupBy(plan => plan.Id).Select(group => group.Last()).ToArray();
                PlanTitles = PlanTitles.Concat(titles).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Value);
            });
            return new(applied, selected, missing, null);
        }
        catch (Exception exception) when (exception is CylonApiException or HttpRequestException or InvalidOperationException or JsonException or OperationCanceledException)
        {
            var applied = _loads.TryApply(request, () => { });
            return new(applied, null, false, applied ? exception : null);
        }
    }

    public void ApplyTargeted(WorkItemReadModel item)
    {
        _changes[item.Id] = (++_revision, item);
        Items = Items.Any(candidate => candidate.Id == item.Id)
            ? Items.Select(candidate => candidate.Id == item.Id ? item : candidate).ToArray()
            : Items.Append(item).ToArray();
    }

    public void UpdateEditedPlan(PlanReadModel plan)
    {
        Plans = Plans.Select(candidate => candidate.Id == plan.Id ? plan : candidate).ToArray();
        PlanTitles = new Dictionary<Guid, string>(PlanTitles) { [plan.Id] = plan.Title };
    }

    public void UpdatePlan(PlanReadModel plan)
    {
        Plans = Plans.Any(candidate => candidate.Id == plan.Id)
            ? Plans.Select(candidate => candidate.Id == plan.Id ? plan : candidate).ToArray()
            : Plans.Append(plan).ToArray();
        PlanTitles = new Dictionary<Guid, string>(PlanTitles) { [plan.Id] = plan.Title };
    }
}

public sealed record FullLoadResult(bool Applied, WorkItemReadModel? SelectedItem, bool SelectionMissing, Exception? Error);
