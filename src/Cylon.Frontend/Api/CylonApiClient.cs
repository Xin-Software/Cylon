using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Contracts.ModelRouting;

namespace Cylon.Frontend.Api;

public sealed class CylonApiClient(HttpClient httpClient)
{
    private KnowledgeWorkspaceIdentity? _mainWorkspace;
    private Guid? _projectId;

    public Guid? ProjectId
    {
        get => _projectId;
        set
        {
            if (value == Guid.Empty) throw new ArgumentException("Project ID cannot be empty.", nameof(value));
            if (_projectId != value) { _mainWorkspace = null; WorkspaceId = null; }
            _projectId = value;
        }
    }

    private readonly Dictionary<(Guid?, Guid?, string), KnowledgeDraft> _knowledgeDrafts = new();
    private long _draftVersion;
    public bool HasKnowledgeDrafts => _knowledgeDrafts.Count > 0;
    public event Action? KnowledgeDraftPresenceChanged;

    public sealed record KnowledgeDraft(string Markdown, long Version, bool SaveFailed);

    public KnowledgeDraft SaveKnowledgeDraft(Guid? projectId, Guid? workspaceId, string reference, string markdown)
    {
        var wasEmpty = _knowledgeDrafts.Count == 0;
        var key = (projectId, workspaceId, reference);
        var failed = _knowledgeDrafts.TryGetValue(key, out var existing) && existing.SaveFailed;
        var draft = new KnowledgeDraft(markdown, ++_draftVersion, failed);
        _knowledgeDrafts[key] = draft;
        if (wasEmpty) KnowledgeDraftPresenceChanged?.Invoke();
        return draft;
    }

    public KnowledgeDraft? GetKnowledgeDraft(Guid? projectId, Guid? workspaceId, string reference) =>
        _knowledgeDrafts.GetValueOrDefault((projectId, workspaceId, reference));

    public void RemoveKnowledgeDraft(Guid? projectId, Guid? workspaceId, string reference, long version)
    {
        var key = (projectId, workspaceId, reference);
        if (_knowledgeDrafts.TryGetValue(key, out var draft) && draft.Version == version)
        {
            _knowledgeDrafts.Remove(key);
            if (_knowledgeDrafts.Count == 0) KnowledgeDraftPresenceChanged?.Invoke();
        }
    }

    public event Action<Guid?, Guid?, string, object>? KnowledgeSaveFailed;

    public void NotifyKnowledgeSaveFailed(Guid? projectId, Guid? workspaceId, string reference, object source)
    {
        var key = (projectId, workspaceId, reference);
        if (_knowledgeDrafts.TryGetValue(key, out var draft))
            _knowledgeDrafts[key] = draft with { SaveFailed = true };
        KnowledgeSaveFailed?.Invoke(projectId, workspaceId, reference, source);
    }

    public event Action<Guid?, Guid?, string, object>? KnowledgeSaved;

    public void NotifyKnowledgeSaved(Guid? projectId, Guid? workspaceId, string reference, object source) =>
        KnowledgeSaved?.Invoke(projectId, workspaceId, reference, source);

    public CylonApiClient CaptureKnowledgeContext() => new(httpClient)
    {
        ProjectId = ProjectId,
        WorkspaceId = WorkspaceId
    };

    public Guid? WorkspaceId { get; set; }

    public async Task<IReadOnlyList<WorkspaceSummary>> ListWorkspacesAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/workspaces");
        using var response = await SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<WorkspaceList>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty workspace response.");
        return result.Items;
    }

    public sealed record WorkspaceSummary(Guid Id, string Branch, DateTimeOffset? LastSynchronizedAt);
    private sealed record WorkspaceList(IReadOnlyList<WorkspaceSummary> Items);

    public async Task<IReadOnlyList<ProjectSummary>> ListProjectsAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/projects");
        using var response = await SendAsync(request, cancellationToken, null);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<ProjectList>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty project response.");
        return result.Items;
    }

    public async Task<ProjectSummary> RenameProjectAsync(Guid id, string name, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/projects/{id}/name")
        {
            Content = JsonContent.Create(new { name, attribution = HumanAttribution }, options: JsonOptions)
        };
        using var response = await SendAsync(request, cancellationToken, null);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProjectSummary>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty project response.");
    }

    public sealed record ProjectSummary(Guid Id, string Name, string Slug);
    private sealed record ProjectList(IReadOnlyList<ProjectSummary> Items);

    private const int PageSize = 100;
    private static readonly object HumanAttribution = new { Kind = "human" };
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    // The storage service allows 256 levels per span response row.
    // The page adds the response object and items array.
    private static readonly JsonSerializerOptions TraceSpanJsonOptions = new(JsonOptions) { MaxDepth = 258 };

    public async Task PurgeTracesAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "api/telemetry/traces")
        {
            Content = JsonContent.Create(new { })
        };
        using var response = await SendAsync(request, cancellationToken, null);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<TracePage> ListTracesAsync(string? traceId, string? startFrom, string? startBefore,
        string? cursor, CancellationToken cancellationToken = default)
    {
        var query = new List<string> { "pageSize=50" };
        foreach (var (key, value) in new[] { ("traceId", traceId), ("startFrom", startFrom),
                     ("startBefore", startBefore), ("cursor", cursor) })
            if (!string.IsNullOrWhiteSpace(value))
                query.Add($"{key}={Uri.EscapeDataString(value)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/telemetry/traces?{string.Join("&", query)}");
        using var response = await SendAsync(request, cancellationToken, null);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TracePage>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty trace response.");
    }

    public async Task<TraceSpanPage> ListTraceSpansAsync(string traceId, string? startFrom, string? startBefore,
        string? cursor, CancellationToken cancellationToken = default)
    {
        var query = new List<string> { "pageSize=50" };
        foreach (var (key, value) in new[] { ("startFrom", startFrom), ("startBefore", startBefore), ("cursor", cursor) })
            if (!string.IsNullOrWhiteSpace(value)) query.Add($"{key}={Uri.EscapeDataString(value)}");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"api/telemetry/traces/{Uri.EscapeDataString(traceId)}/spans?{string.Join("&", query)}");
        using var response = await SendAsync(request, cancellationToken, null);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TraceSpanPage>(TraceSpanJsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty span response.");
    }

    private const string ModelRoutingPath = "api/settings/model-routing";

    public Task<Versioned<ModelRoutingSettings>> GetModelRoutingSettingsAsync(
        CancellationToken cancellationToken = default) =>
        GetVersionedAsync<ModelRoutingSettings>(ModelRoutingPath, cancellationToken);

    public async Task<Versioned<ModelRoutingSettings>> SaveModelRoutingSettingsAsync(
        ModelRoutingSettings settings, string etag, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, ModelRoutingPath)
        {
            Content = JsonContent.Create(new
            {
                settings.Low,
                settings.Medium,
                settings.High,
                settings.VeryHigh,
                settings.StrictModelEnforcement,
                attribution = HumanAttribution
            }, options: JsonOptions)
        };
        request.Headers.IfMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag));
        using var response = await SendAsync(request, cancellationToken);
        return await ReadVersionedAsync<ModelRoutingSettings>(response, cancellationToken);
    }

    public async Task<ApiPage<WorkItemReadModel>> ListWorkItemsAsync(
        WorkItemStatus? status,
        WorkItemKind? kind,
        int page,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={PageSize}" };
        if (status is not null)
            query.Add($"status={EnumName(status.Value)}");
        if (kind is not null)
            query.Add($"kind={EnumName(kind.Value)}");
        return await GetAsync<ApiPage<WorkItemReadModel>>(
            $"api/work-items?{string.Join("&", query)}", cancellationToken);
    }

    public async Task<ApiPage<WorkItemReadModel>> ListAllWorkItemsAsync(
        WorkItemStatus? status,
        WorkItemKind? kind,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var firstPage = await ListWorkItemsAsync(status, kind, 1, cancellationToken);
            var items = new List<WorkItemReadModel>(firstPage.Items);
            for (var page = 2; page <= firstPage.TotalPages; page++)
            {
                var nextPage = await ListWorkItemsAsync(status, kind, page, cancellationToken);
                items.AddRange(nextPage.Items);
            }

            if (items.Select(item => item.Id).Distinct().Count() == items.Count && items.Count == firstPage.TotalCount)
                return firstPage with { Items = items };
        }

        throw new InvalidOperationException("Work items changed while loading. Please retry.");
    }

    public async Task<Guid> CreateWorkItemAsync(
        string title,
        string description,
        WorkItemKind kind,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/work-items")
        {
            Content = JsonContent.Create(
                new { title, description, kind, attribution = HumanAttribution },
                options: JsonOptions)
        };
        using var response = await SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<WorkItemIdResponse>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty create-work-item response.");
        return result.Id;
    }

    public async Task<Guid[]> DecomposeWorkItemAsync(
        Guid parentId,
        string title,
        string description,
        WorkItemKind kind,
        string etag,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/work-items/{parentId:D}/decomposition")
        {
            Content = JsonContent.Create(new
            {
                children = new[]
                {
                    new
                    {
                        referenceId = Guid.NewGuid(),
                        parentId,
                        title,
                        description,
                        kind,
                        dependencies = Array.Empty<Guid>(),
                        verificationCriteria = Array.Empty<object>()
                    }
                },
                attribution = HumanAttribution
            }, options: JsonOptions)
        };
        request.Headers.IfMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag));
        using var response = await SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        try
        {
            var result = await response.Content.ReadFromJsonAsync<WorkItemIdsApiResponse>(JsonOptions, cancellationToken);
            if (result?.Ids is not { Length: 1 } || result.Ids[0] == Guid.Empty)
                throw new JsonException("The decomposition response did not contain one child ID.");
            return result.Ids;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException or IOException)
        {
            throw new WorkItemDecompositionResponseException(exception);
        }
    }

    public Task<ApiPage<PlanReadModel>> ListPlansAsync(
        PlanStatus? status,
        int page,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (status is not null)
            query.Add($"status={EnumName(status.Value)}");
        return GetAsync<ApiPage<PlanReadModel>>($"api/plans?{string.Join("&", query)}", cancellationToken);
    }

    public async Task<ApiPage<PlanReadModel>> ListAllPlansAsync(CancellationToken cancellationToken = default)
    {
        var firstPage = await ListPlansAsync(null, 1, PageSize, cancellationToken);
        var plans = new List<PlanReadModel>(firstPage.Items);
        for (var page = 2; page <= firstPage.TotalPages; page++)
        {
            var nextPage = await ListPlansAsync(null, page, PageSize, cancellationToken);
            plans.AddRange(nextPage.Items);
        }

        return firstPage with { Items = plans };
    }

    public Task<Versioned<WorkItemReadModel>> GetWorkItemAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        GetVersionedAsync<WorkItemReadModel>($"api/work-items/{id:D}", cancellationToken);

    public Task<ApiHistory<WorkExecutionReadModel>> GetWorkExecutionsAsync(
        Guid id, CancellationToken cancellationToken = default) =>
        GetAsync<ApiHistory<WorkExecutionReadModel>>($"api/work-items/{id:D}/executions", cancellationToken);

    public Task<ApiHistory<WorkReviewReadModel>> GetWorkReviewsAsync(
        Guid id, CancellationToken cancellationToken = default) =>
        GetAsync<ApiHistory<WorkReviewReadModel>>($"api/work-items/{id:D}/reviews", cancellationToken);

    public Task MarkWorkItemReadyAsync(Guid id, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/ready",
            new { attribution = HumanAttribution }, etag, cancellationToken);

    public Task UnblockWorkItemAsync(Guid id, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/unblock",
            new { attribution = HumanAttribution }, etag, cancellationToken);

    public Task CancelWorkItemAsync(Guid id, string reason, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/cancel",
            new { reason, attribution = HumanAttribution }, etag, cancellationToken);

    public Task StartWorkExecutionAsync(Guid id, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/executions",
            new { attribution = HumanAttribution }, etag, cancellationToken);

    public Task CompleteWorkExecutionAsync(Guid id, Guid executionId, WorkExecutionOutcome outcome,
        string summary, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/executions/{executionId:D}/complete",
            new { outcome, summary, attribution = HumanAttribution }, etag, cancellationToken);

    public Task RecoverWorkExecutionModelMismatchAsync(Guid id, Guid executionId, ModelMismatchRecoveryDecision decision,
        string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/executions/{executionId:D}/model-mismatch/recover",
            new { decision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task ReviewSuccessfulExecutionAsync(Guid id, Guid executionId, WorkReviewCriterionInput[] criterionResults,
        string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/executions/{executionId:D}/review/success",
            new { criterionResults, attribution = HumanAttribution }, etag, cancellationToken);

    public Task ReviewFailedExecutionAsync(Guid id, Guid executionId, WorkRecoveryDecision recoveryDecision,
        string cause, string recommendation, string? recoveryReason, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/executions/{executionId:D}/review/failure",
            new { recoveryDecision, cause, recommendation, recoveryReason, attribution = HumanAttribution },
            etag, cancellationToken);

    public Task ReviewFailedExecutionAndDecomposeAsync(Guid id, Guid executionId, string cause, string recommendation,
        string recoveryReason, bool resolutionIsClear, WorkItemChildSpecification[] children,
        string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/work-items/{id:D}/executions/{executionId:D}/review/decompose",
            new { cause, recommendation, recoveryReason, resolutionIsClear, children, attribution = HumanAttribution },
            etag, cancellationToken);

    public Task<KnowledgeDocumentPage> ListKnowledgeAsync(
        string? continuationToken = null, CancellationToken cancellationToken = default) =>
        GetKnowledgeResponseAsync<KnowledgeDocumentPage>($"api/knowledge/documents?pageSize=25{ContinuationQuery(continuationToken)}", cancellationToken);

    public Task<KnowledgeDocumentReadModel> GetKnowledgeAsync(
        string reference, string? continuationToken = null, CancellationToken cancellationToken = default) =>
        GetKnowledgeResponseAsync<KnowledgeDocumentReadModel>(
            $"api/knowledge/documents/by-reference?reference={Uri.EscapeDataString(reference)}{ContinuationQuery(continuationToken)}", cancellationToken);

    public async Task<KnowledgeRelationshipPage> GetKnowledgeRelationshipsAsync(
        string reference,
        string? continuationToken = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/knowledge/relationships/query")
        {
            Content = JsonContent.Create(
                new GetKnowledgeRelationshipsQuery(
                    reference,
                    KnowledgeRelationshipDirection.Both,
                    PageSize: 50,
                    ContinuationToken: continuationToken),
                options: JsonOptions)
        };
        using var response = await SendKnowledgeAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var page = await response.Content.ReadFromJsonAsync<KnowledgeRelationshipPage>(JsonOptions, cancellationToken);
        if (page?.Items is null || page.Items.Any(item => item is null
            || string.IsNullOrWhiteSpace(item.FromReference)
            || string.IsNullOrWhiteSpace(item.ToReference)
            || string.IsNullOrWhiteSpace(item.Relation)))
            throw new JsonException("The relationship response must contain an array of valid relationship rows.");
        return page;
    }

    private static string ContinuationQuery(string? token) =>
        token is null ? "" : $"&continuationToken={Uri.EscapeDataString(token)}";

    public Task<Versioned<PlanReadModel>> GetPlanAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        GetVersionedAsync<PlanReadModel>($"api/plans/{id:D}", cancellationToken);

    public Task SetPlanTitleAsync(
        Guid id, string title, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Put, $"api/plans/{id:D}/title",
            new { title, expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task AcceptPlanAsync(
        Guid id, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/plans/{id:D}/agreement",
            new { expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task ClosePlanAsync(
        Guid id, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/plans/{id:D}/close",
            new { expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task AbandonPlanAsync(
        Guid id, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/plans/{id:D}/abandon",
            new { expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task SetPlanBodyAsync(
        Guid id, string body, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Put, $"api/plans/{id:D}/body",
            new { body, expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task AddPlanChecklistItemAsync(
        Guid id, string text, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Post, $"api/plans/{id:D}/checklist",
            new { text, expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task EditPlanChecklistItemAsync(
        Guid id, Guid itemId, string text, int revision, string etag,
        CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Put, $"api/plans/{id:D}/checklist/{itemId:D}",
            new { text, expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task RemovePlanChecklistItemAsync(
        Guid id, Guid itemId, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Delete, $"api/plans/{id:D}/checklist/{itemId:D}",
            new { expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task ReorderPlanChecklistAsync(
        Guid id, Guid[] itemIds, int revision, string etag, CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Put, $"api/plans/{id:D}/checklist/order",
            new { itemIds, expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public Task SetPlanChecklistItemCheckedAsync(
        Guid id, Guid itemId, bool isChecked, int revision, string etag,
        CancellationToken cancellationToken = default) =>
        MutatePlanAsync(HttpMethod.Put, $"api/plans/{id:D}/checklist/{itemId:D}/checked",
            new { isChecked, expectedRevision = revision, attribution = HumanAttribution }, etag, cancellationToken);

    public async Task UpdateKnowledgeAsync(KnowledgeDocumentReadModel document, string markdown, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/knowledge/concepts/{document.Id:D}")
        {
            Content = JsonContent.Create(new { markdown, document.Title, document.Description, type = document.Type ?? "",
                document.Tags, document.Sources, document.Lifecycle, attribution = HumanAttribution }, options: JsonOptions)
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{document.Revision}\"");
        using var response = await SendKnowledgeAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task<T> GetKnowledgeResponseAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendKnowledgeAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty response.");
    }

    private async Task<HttpResponseMessage> SendKnowledgeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        while (true)
        {
            var projectId = _projectId;
            var workspace = WorkspaceId is { } selected ? new KnowledgeWorkspaceIdentity(selected) : _mainWorkspace;
            if (workspace is null && projectId is not null)
                throw new InvalidOperationException("Select a knowledge workspace first.");
            if (workspace is null)
            {
                using var workspaceRequest = new HttpRequestMessage(HttpMethod.Get, "api/workspaces/main");
                using var workspaceResponse = await SendAsync(workspaceRequest, cancellationToken, projectId);
                await EnsureSuccessAsync(workspaceResponse, cancellationToken);
                workspace = await workspaceResponse.Content.ReadFromJsonAsync<KnowledgeWorkspaceIdentity>(JsonOptions, cancellationToken)
                    ?? throw new InvalidOperationException("The API returned an empty response.");
                if (_projectId != projectId) continue;
                _mainWorkspace = workspace;
            }
            request.Headers.Add(KnowledgeWorkspaceIdentity.Header, workspace.Id.ToString("D"));
            return await SendAsync(request, cancellationToken, projectId);
        }
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty response.");
    }

    private async Task<Versioned<T>> GetVersionedAsync<T>(
        string path,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(request, cancellationToken);
        return await ReadVersionedAsync<T>(response, cancellationToken);
    }

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        SendAsync(request, cancellationToken, _projectId);

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken, Guid? projectId)
    {
        if (projectId is { } id)
            request.Headers.Add("X-Cylon-Project", id.ToString("D"));
        return httpClient.SendAsync(request, cancellationToken);
    }

    private static async Task<Versioned<T>> ReadVersionedAsync<T>(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty response.");
        var etag = response.Headers.ETag?.ToString()
            ?? throw new InvalidOperationException("The API response did not include an ETag.");
        return new Versioned<T>(value, etag);
    }

    private async Task MutatePlanAsync(
        HttpMethod method,
        string path,
        object payload,
        string etag,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(payload, options: JsonOptions)
        };
        request.Headers.IfMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag));
        using var response = await SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        ApiProblem? problem = null;
        try
        {
            problem = await response.Content.ReadFromJsonAsync<ApiProblem>(JsonOptions, cancellationToken);
        }
        catch (JsonException)
        {
        }

        throw new CylonApiException(
            response.StatusCode,
            problem?.Code ?? "request_failed",
            problem?.Title ?? response.ReasonPhrase ?? "The API request failed.",
            problem?.Detail,
            problem?.TraceId);
    }

    private static string EnumName<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }
}

public sealed record ApiPage<T>(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<T> Items,
    int? UnfilteredTotalCount = null);

public sealed record Versioned<T>(T Value, string ETag);

public sealed record ApiHistory<T>(IReadOnlyList<T> Items);

public sealed class CylonApiException(
    HttpStatusCode statusCode,
    string code,
    string title,
    string? detail,
    string? traceId) : Exception(title)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public string? Detail { get; } = detail;
    public string? TraceId { get; } = traceId;
}

public sealed class WorkItemDecompositionResponseException(Exception innerException)
    : Exception("The API accepted child creation, but its response could not be read.", innerException);

internal sealed record WorkItemIdsApiResponse(Guid[] Ids);

internal sealed record ApiProblem(string? Title, string? Detail, string? Code, string? TraceId);

public sealed record TraceSummary(string TraceId, string LatestStartTime, long MatchingSpanCount);
public sealed record TracePage(IReadOnlyList<TraceSummary> Items, string? NextCursor);

public sealed record TraceSpan(string TraceId, string SpanId, string StartTime, long FirstReceipt, JsonElement Payload);
public sealed record TraceSpanPage(IReadOnlyList<TraceSpan> Items, string? NextCursor);
