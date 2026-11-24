using System.Net;
using System.Text.Json;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Frontend.Api;
using Microsoft.AspNetCore.Components;

namespace Cylon.Frontend.Components.WorkItems;

public partial class WorkItemLifecycle
{
    [Inject] private CylonApiClient Api { get; set; } = default!;
    [Parameter, EditorRequired] public WorkItemReadModel Item { get; set; } = default!;
    [Parameter] public EventCallback<Guid[]?> OnChanged { get; set; }
    [Parameter] public EventCallback<WorkItemReadModel> OnItemRefreshed { get; set; }
    [Parameter] public IReadOnlyList<WorkItemReadModel> RelatedItems { get; set; } = [];
    [Parameter] public bool RelatedItemsLoaded { get; set; }
    [Parameter] public string PlanTitle { get; set; } = "No plan";
    [Parameter] public EventCallback<WorkItemReadModel> OnNavigate { get; set; }
    [Parameter] public bool ShowItemTitle { get; set; } = true;
    [Parameter] public bool ShowDetails { get; set; } = true;

    private Versioned<WorkItemReadModel>? _current;
    private IReadOnlyList<WorkExecutionReadModel> _executions = [];
    private IReadOnlyList<WorkReviewReadModel> _reviews = [];
    private readonly Dictionary<Guid, bool?> _criterionResults = [];
    private WorkItemChildSpecification[] _children = [];
    private WorkExecutionOutcome _outcome = WorkExecutionOutcome.Succeeded;
    private WorkRecoveryDecision _recovery = WorkRecoveryDecision.Retry;
    private string _summary = "";
    private string _cause = "";
    private string _recommendation = "";
    private string _reason = "";
    private bool _resolutionIsClear;
    private Guid[]? _pendingChangedIds;
    private bool _pendingRecovery;
    private bool _busy;
    private bool _notificationPending;
    private bool _refreshRequired = true;
    private string? _error;
    private string? _notice;

    private bool Disabled => _busy || _refreshRequired || _current is null;
    private WorkExecutionReadModel? CurrentExecution =>
        _executions.FirstOrDefault(execution => execution.Id == _current?.Value.CurrentExecutionId);
    public bool IsBusy => _busy;
    public bool HasDraft => _criterionResults.Count > 0 || _children.Length > 0
        || _outcome != WorkExecutionOutcome.Succeeded || _recovery != WorkRecoveryDecision.Retry
        || _resolutionIsClear || !string.IsNullOrEmpty(_summary) || !string.IsNullOrEmpty(_cause)
        || !string.IsNullOrEmpty(_recommendation) || !string.IsNullOrEmpty(_reason);
    private bool CanReviewFailure => !string.IsNullOrWhiteSpace(_cause)
        && !string.IsNullOrWhiteSpace(_recommendation)
        && (_recovery == WorkRecoveryDecision.Retry || !string.IsNullOrWhiteSpace(_reason))
        && (_recovery != WorkRecoveryDecision.Decompose || _resolutionIsClear
            && _children.Length > 0 && _children.All(child => !string.IsNullOrWhiteSpace(child.Title)));

    private string StatusExplanation => (_current?.Value ?? Item).Status switch
    {
        WorkItemStatus.Backlog => "This item needs preparation before it becomes Ready.",
        WorkItemStatus.Ready => "This item can start when its dependencies meet the domain rules.",
        WorkItemStatus.Rejected => "The criterion review rejected this item. A new execution can address the failed criteria.",
        WorkItemStatus.InProgress => "An attempt is active. Complete it before review, cancellation, or another attempt.",
        WorkItemStatus.AwaitingReview => "The attempt is complete. Record its review before another attempt or cancellation.",
        WorkItemStatus.Blocked when _current?.Value.CurrentExecutionId is not null =>
            "The completed attempt used a model that did not match the requested route.",
        WorkItemStatus.Blocked => "Recovery remains unresolved. Unblock this item when the cause is resolved, or cancel it.",
        WorkItemStatus.Done => "The review approved this item. This state is terminal.",
        WorkItemStatus.Cancelled => "This item was cancelled. This state is terminal.",
        _ => "Reload the item to inspect its current status."
    };

    protected override Task OnInitializedAsync() => LoadCurrentAsync(false);

    private Task ReloadAsync() => LoadCurrentAsync(true);

    public async Task RefreshFromNotificationAsync()
    {
        if (_busy)
        {
            _notificationPending = true;
            return;
        }
        if (HasDraft)
            return;
        await LoadCurrentAsync(false);
        // The parent calls this outside an event handler, so no render follows automatically.
        StateHasChanged();
    }

    private async Task LoadCurrentAsync(bool notifyParent)
    {
        if (_busy)
            return;
        _busy = true;
        if (notifyParent || (_pendingChangedIds is null && !_pendingRecovery))
        {
            _error = null;
            _notice = null;
        }
        try
        {
            await RefreshAsync();
            if (!notifyParent && (_pendingChangedIds is not null || _pendingRecovery))
                _refreshRequired = true;
            if (notifyParent)
            {
                await OnChanged.InvokeAsync(_pendingRecovery ? null : _pendingChangedIds);
                _pendingChangedIds = null;
                _pendingRecovery = false;
            }
        }
        catch (Exception exception) when (IsRequestFailure(exception))
        {
            _refreshRequired = true;
            _error = $"Current state could not be loaded. Reload before another action. {Describe(exception)}";
        }
        finally
        {
            _busy = false;
            await DrainNotificationAsync();
        }
    }

    private async Task DrainNotificationAsync()
    {
        if (!_notificationPending || HasDraft)
            return;
        _notificationPending = false;
        await RefreshFromNotificationAsync();
    }

    private async Task RefreshAsync()
    {
        Versioned<WorkItemReadModel> current;
        ApiHistory<WorkExecutionReadModel> executions;
        ApiHistory<WorkReviewReadModel> reviews;
        try
        {
            current = await Api.GetWorkItemAsync(Item.Id);
            executions = await Api.GetWorkExecutionsAsync(Item.Id);
            reviews = await Api.GetWorkReviewsAsync(Item.Id);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new InvalidRefreshResponseException(exception);
        }
        _current = current;
        _executions = executions.Items;
        _reviews = reviews.Items;
        _refreshRequired = false;
        await OnItemRefreshed.InvokeAsync(current.Value);
    }

    private async Task MutateAsync(Func<Versioned<WorkItemReadModel>, Task> mutation, bool needsRecovery = false)
    {
        if (Disabled)
            return;
        _busy = true;
        _notice = null;
        _error = null;
        var wrote = false;
        Guid[] changedIds = [Item.Id];
        try
        {
            await mutation(_current!);
            wrote = true;
            _refreshRequired = true;
            _pendingChangedIds = changedIds;
            _pendingRecovery = needsRecovery;
            await RefreshAsync();
            _criterionResults.Clear();
            _children = [];
            _resolutionIsClear = false;
            _recovery = WorkRecoveryDecision.Retry;
            _outcome = WorkExecutionOutcome.Succeeded;
            _summary = _cause = _recommendation = _reason = "";
            _notice = "The action succeeded. Current state and history are loaded.";
        }
        catch (Exception exception) when (IsRequestFailure(exception))
        {
            var uncertain = exception is not CylonApiException api || (int)api.StatusCode >= 500;
            _pendingRecovery = needsRecovery && (wrote || uncertain);
            _refreshRequired = wrote || uncertain
                || exception is CylonApiException { StatusCode: HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed };
            _error = wrote
                ? $"The action was accepted, but refresh failed. Reload current state. {Describe(exception)}"
                : uncertain
                    ? $"The action outcome is unknown. Reload current state before another action. {Describe(exception)}"
                    : $"The action was rejected. {Describe(exception)}";
        }
        finally
        {
            try
            {
                if (wrote)
                {
                    try
                    {
                        await OnChanged.InvokeAsync(_pendingRecovery ? null : changedIds);
                        if (!_refreshRequired)
                        {
                            _pendingChangedIds = null;
                            _pendingRecovery = false;
                        }
                    }
                    catch (Exception exception) when (IsRequestFailure(exception))
                    {
                        _refreshRequired = true;
                        _notice = null;
                        _error ??= $"The action was accepted, but refresh failed. Reload current state. {Describe(exception)}";
                    }
                }
            }
            finally
            {
                _busy = false;
                await DrainNotificationAsync();
            }
        }
    }

    private Task MarkReadyAsync() => MutateAsync(current => Api.MarkWorkItemReadyAsync(Item.Id, current.ETag));
    private Task StartAsync() => MutateAsync(current => Api.StartWorkExecutionAsync(Item.Id, current.ETag));
    private Task UnblockAsync() => MutateAsync(current => Api.UnblockWorkItemAsync(Item.Id, current.ETag));
    private Task CancelAsync() => MutateAsync(current => Api.CancelWorkItemAsync(Item.Id, _reason, current.ETag));
    private Task CompleteAsync() => MutateAsync(current => Api.CompleteWorkExecutionAsync(Item.Id,
        current.Value.CurrentExecutionId!.Value, _outcome, _summary, current.ETag));
    private Task RecoverModelMismatchAsync(ModelMismatchRecoveryDecision decision) =>
        MutateAsync(current => Api.RecoverWorkExecutionModelMismatchAsync(Item.Id,
            current.Value.CurrentExecutionId!.Value, decision, current.ETag));

    private Task ReviewSuccessAsync() => MutateAsync(current => Api.ReviewSuccessfulExecutionAsync(Item.Id,
        current.Value.CurrentExecutionId!.Value, current.Value.VerificationCriteria
            .Select(criterion => new WorkReviewCriterionInput(criterion.Id, _criterionResults[criterion.Id]!.Value)).ToArray(),
        current.ETag));
    private Task ReviewFailureAsync() => MutateAsync(current => _recovery == WorkRecoveryDecision.Decompose
        ? Api.ReviewFailedExecutionAndDecomposeAsync(Item.Id, current.Value.CurrentExecutionId!.Value, _cause,
            _recommendation, _reason, _resolutionIsClear, _children, current.ETag)
        : Api.ReviewFailedExecutionAsync(Item.Id, current.Value.CurrentExecutionId!.Value, _recovery,
            _cause, _recommendation, _reason, current.ETag),
        _recovery == WorkRecoveryDecision.Decompose);
    private void SetChildren(WorkItemChildSpecification[] children) => _children = children;
    private void SetCriterionResult(Guid id, ChangeEventArgs args) =>
        _criterionResults[id] = bool.TryParse(args.Value?.ToString(), out var passed) ? passed : null;
    private static bool IsRequestFailure(Exception exception) =>
        exception is CylonApiException or HttpRequestException or OperationCanceledException
            or InvalidRefreshResponseException;
    private static string Describe(Exception exception) => exception switch
    {
        CylonApiException api => $"{(int)api.StatusCode} {api.Code}: {api.Detail ?? api.Message} (trace {api.TraceId ?? "unavailable"})",
        OperationCanceledException => "The request timed out.",
        InvalidRefreshResponseException => "The API returned an invalid response.",
        _ => "The API could not be reached."
    };

    private sealed class InvalidRefreshResponseException(Exception innerException)
        : Exception("The API returned an invalid response.", innerException);
}
