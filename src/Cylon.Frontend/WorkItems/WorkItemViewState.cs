using System.Text.Json;
using Cylon.Application.Contracts.WorkItems;

namespace Cylon.Frontend.WorkItems;

public sealed class WorkItemViewState
{
    private static readonly string[] SupportedViews = ["tree", "board", "list"];
    private readonly HashSet<Guid> _expandedNodeIds = [];
    private readonly HashSet<string> _expandedSectionKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedSectionKeys = new(StringComparer.Ordinal);

    public WorkItemViewContext Context { get; private set; } = WorkItemViewContext.Default;

    public event Action? ExpandedStateChanged;

    public IReadOnlySet<Guid> ExpandedNodeIds => _expandedNodeIds.ToHashSet();

    public IReadOnlySet<string> ExpandedSectionKeys => _expandedSectionKeys.ToHashSet(StringComparer.Ordinal);

    public bool IsExpanded(Guid nodeId) => _expandedNodeIds.Contains(nodeId);

    public bool IsSectionExpanded(string sectionKey, bool defaultExpanded) =>
        _expandedSectionKeys.Contains(sectionKey) || (defaultExpanded && !_collapsedSectionKeys.Contains(sectionKey));

    public void SetExpanded(Guid nodeId, bool expanded)
    {
        var changed = expanded
            ? _expandedNodeIds.Add(nodeId)
            : _expandedNodeIds.Remove(nodeId);
        if (changed)
            ExpandedStateChanged?.Invoke();
    }

    public void SetScopeExpanded(IEnumerable<Guid> nodeIds, bool expanded)
    {
        var changed = false;
        foreach (var nodeId in nodeIds)
        {
            changed |= expanded
                ? _expandedNodeIds.Add(nodeId)
                : _expandedNodeIds.Remove(nodeId);
        }
        if (changed)
            ExpandedStateChanged?.Invoke();
    }

    public void SetSectionExpanded(string sectionKey, bool expanded)
    {
        var changed = expanded
            ? _expandedSectionKeys.Add(sectionKey) | _collapsedSectionKeys.Remove(sectionKey)
            : _collapsedSectionKeys.Add(sectionKey) | _expandedSectionKeys.Remove(sectionKey);
        if (changed)
            ExpandedStateChanged?.Invoke();
    }

    public void SetView(string view) =>
        Context = Context with { View = view };

    public void SetStatusFilters(IEnumerable<WorkItemStatus> statuses) =>
        Context = Context with
        {
            StatusFilters = statuses.ToHashSet()
        };

    public void SetKindFilters(IEnumerable<WorkItemKind> kinds) =>
        Context = Context with
        {
            KindFilters = kinds.ToHashSet()
        };

    public void ResetFilters() =>
        Context = Context with
        {
            StatusFilters = WorkItemViewContext.CreateDefaultStatusFilters(),
            KindFilters = WorkItemViewContext.CreateDefaultKindFilters()
        };

    public void SetSearchText(string searchText) =>
        Context = Context with { SearchText = searchText };

    public void SetSelectedItem(Guid? itemId) =>
        Context = Context with { SelectedItemId = itemId };

    public void SetBranch(Guid? itemId) =>
        Context = Context with { BranchId = itemId };

    public bool Matches(WorkItemReadModel item)
    {
        var search = Context.SearchText.Trim();
        return Context.StatusFilters.Contains(item.Status) &&
               Context.KindFilters.Contains(item.Kind) &&
               (search.Length == 0 ||
                item.Title.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                item.Description.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                item.Id.ToString("N")[..8].IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    public IReadOnlyList<WorkItemReadModel> FilterItems(IEnumerable<WorkItemReadModel> items)
        => items.Where(Matches).ToArray();

    public void ReadUrl(string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        var query = ParseQuery(uri.Query);
        var view = GetSingle(query, "view");
        var item = GetSingle(query, "item");
        var branch = GetSingle(query, "branch");

        Context = new WorkItemViewContext(
            SupportedViews.Contains(view, StringComparer.OrdinalIgnoreCase) ? view!.ToLowerInvariant() : "tree",
            ReadFilterValues<WorkItemStatus>(query, "status", WorkItemViewContext.CreateDefaultStatusFilters()),
            ReadFilterValues<WorkItemKind>(query, "kind", WorkItemViewContext.CreateDefaultKindFilters()),
            GetSingle(query, "search") ?? "",
            Guid.TryParse(item, out var selectedItemId) && selectedItemId != Guid.Empty
                ? selectedItemId
                : null,
            Guid.TryParse(branch, out var branchId) && branchId != Guid.Empty ? branchId : null);
    }

    public string WriteUrl(string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        var query = ParseQuery(uri.Query);
        foreach (var key in new[] { "view", "status", "kind", "plan", "search", "item", "branch" })
            query.Remove(key);

        Add(query, "view", Context.View == "tree" ? null : Context.View);
        WriteFilterValues(query, "status", Context.StatusFilters,
            WorkItemViewContext.Default.StatusFilters);
        WriteFilterValues(query, "kind", Context.KindFilters,
            WorkItemViewContext.Default.KindFilters);
        Add(query, "search", string.IsNullOrEmpty(Context.SearchText) ? null : Context.SearchText);
        Add(query, "item", Context.SelectedItemId?.ToString("D"));
        Add(query, "branch", Context.BranchId?.ToString("D"));

        var queryString = string.Join("&", query.SelectMany(pair =>
            pair.Value.Select(value => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(value)}")));
        var path = uri.GetLeftPart(UriPartial.Path);
        return $"{path}{(queryString.Length == 0 ? "" : $"?{queryString}")}{uri.Fragment}";
    }

    public string SerializeExpandedState() =>
        JsonSerializer.Serialize(new ExpandedState(
            _expandedNodeIds.Order().Select(id => id.ToString("D")).ToArray(),
            _expandedSectionKeys.Order(StringComparer.Ordinal).ToArray(),
            _collapsedSectionKeys.Order(StringComparer.Ordinal).ToArray()));

    public void RestoreExpandedState(string? serialized)
    {
        if (string.IsNullOrWhiteSpace(serialized))
            return;

        try
        {
            var state = JsonSerializer.Deserialize<ExpandedState>(serialized);
            if (state is null)
                return;

            RestoreExpandedNodeIds(JsonSerializer.Serialize(state.NodeIds ?? []));
            _expandedSectionKeys.Clear();
            _collapsedSectionKeys.Clear();
            foreach (var sectionKey in state.ExpandedSectionKeys ?? [])
                _expandedSectionKeys.Add(sectionKey);
            foreach (var sectionKey in state.CollapsedSectionKeys ?? [])
                _collapsedSectionKeys.Add(sectionKey);
        }
        catch (JsonException)
        {
        }
    }

    public void RestoreExpandedNodeIds(string? serialized)
    {
        if (string.IsNullOrWhiteSpace(serialized))
            return;

        try
        {
            using var document = JsonDocument.Parse(serialized);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return;

            _expandedNodeIds.Clear();
            foreach (var value in document.RootElement.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.String &&
                    Guid.TryParse(value.GetString(), out var nodeId) &&
                    nodeId != Guid.Empty)
                    _expandedNodeIds.Add(nodeId);
            }
        }
        catch (JsonException)
        {
        }
    }

    private static Dictionary<string, List<string>> ParseQuery(string query)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = segment.IndexOf('=');
            var key = Decode(separator < 0 ? segment : segment[..separator]);
            var value = Decode(separator < 0 ? "" : segment[(separator + 1)..]);
            if (!result.TryGetValue(key, out var values))
                result.Add(key, values = []);
            values.Add(value);
        }
        return result;
    }

    private static string? GetSingle(Dictionary<string, List<string>> query, string key) =>
        query.TryGetValue(key, out var values) && values.Count == 1 ? values[0] : null;

    private static IReadOnlySet<TEnum> ReadFilterValues<TEnum>(
        Dictionary<string, List<string>> query,
        string key,
        IReadOnlySet<TEnum> defaults)
        where TEnum : struct, Enum
    {
        if (!query.TryGetValue(key, out var values))
            return defaults;

        if (values.All(string.IsNullOrEmpty))
            return new HashSet<TEnum>();

        var parsed = values
            .Select(ParseEnum<TEnum>)
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .ToHashSet();
        return parsed.Count == 0 ? defaults : parsed;
    }

    private static TEnum? ParseEnum<TEnum>(string? value) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(value, true, out var parsed) &&
        Enum.IsDefined(parsed) &&
        string.Equals(Enum.GetName(parsed), value, StringComparison.OrdinalIgnoreCase)
            ? parsed
            : null;

    private static void Add(Dictionary<string, List<string>> query, string key, string? value)
    {
        if (value is not null)
            query.Add(key, [value]);
    }

    private static void WriteFilterValues<TEnum>(
        Dictionary<string, List<string>> query,
        string key,
        IReadOnlySet<TEnum> values,
        IReadOnlySet<TEnum> defaults)
        where TEnum : struct, Enum
    {
        if (values.SetEquals(defaults))
            return;

        var selected = Enum.GetValues<TEnum>()
            .Where(values.Contains)
            .Select(value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString()))
            .ToList();
        query.Add(key, selected.Count == 0 ? [""] : selected);
    }

    private static string Decode(string value) =>
        Uri.UnescapeDataString(value.Replace('+', ' '));

    private sealed record ExpandedState(
        string[]? NodeIds,
        string[]? ExpandedSectionKeys,
        string[]? CollapsedSectionKeys);
}

public sealed record WorkItemViewContext(
    string View,
    IReadOnlySet<WorkItemStatus> StatusFilters,
    IReadOnlySet<WorkItemKind> KindFilters,
    string SearchText,
    Guid? SelectedItemId,
    Guid? BranchId = null)
{
    public static WorkItemViewContext Default { get; } =
        new("tree", CreateDefaultStatusFilters(), CreateDefaultKindFilters(), "", null);

    public static IReadOnlySet<WorkItemStatus> CreateDefaultStatusFilters() =>
        Enum.GetValues<WorkItemStatus>()
            .Where(status => status is not (WorkItemStatus.Done or WorkItemStatus.Cancelled))
            .ToHashSet();

    public static IReadOnlySet<WorkItemKind> CreateDefaultKindFilters() =>
        Enum.GetValues<WorkItemKind>().ToHashSet();
}
