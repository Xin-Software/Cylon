using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.Plans;
using Cylon.Frontend.Components.WorkItems;
using Cylon.Frontend.Pages;
using Cylon.Frontend.WorkItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemsTests
{
    [Fact]
    public async Task ExplorerFilters_AreIndependentAndRetainedWhenSwitching()
    {
        var matchingItem = Item(WorkItemStatus.Ready, title: "Needle work");
        var otherItem = Item(WorkItemStatus.Backlog, title: "Other work");
        var plans = new[]
        {
            Plan(Guid.NewGuid(), "Alpha draft"),
            Plan(Guid.NewGuid(), "Alpha agreed") with { Status = PlanStatus.Agreed },
            Plan(Guid.NewGuid(), "Beta agreed") with { Status = PlanStatus.Agreed }
        };
        await using var board = new Board(
            _ => Task.FromResult(Response([matchingItem, otherItem])),
            _ => Task.FromResult(PlansResponse(plans)));
        await board.RenderAsync();
        await board.InvokeAsync("ChangeSearchAsync", "needle");
        await board.InvokeAsync("ChangeStatusFiltersAsync", new[] { WorkItemStatus.Ready });
        await board.InvokeAsync("ChangeKindFiltersAsync", new[] { WorkItemKind.Implementation });

        var html = await board.InvokeAsync("ChangeExplorer", "plans");
        Assert.Contains("Search plans", html);
        Assert.Contains("Plan status filter", html);
        Assert.DoesNotContain("Kind filter", html);
        Assert.Contains("Alpha draft", html);
        Assert.Contains("Beta agreed", html);

        await board.InvokeAsync("ChangePlanSearch", "ALPHA");
        html = await board.InvokeAsync("ChangePlanStatusFilters", new[] { PlanStatus.Agreed });
        Assert.Contains("Alpha agreed", html);
        Assert.DoesNotContain("Alpha draft", html);
        Assert.DoesNotContain("Beta agreed", html);

        html = await board.InvokeAsync("ChangeExplorer", "work-items");
        Assert.Contains("Search work items", html);
        Assert.Contains("Kind filter", html);
        Assert.Contains("Needle work", html);
        Assert.DoesNotContain("Other work", html);
        Assert.Equal("needle", board.State.Context.SearchText);
        Assert.True(board.State.Context.StatusFilters.SetEquals([WorkItemStatus.Ready]));
        Assert.True(board.State.Context.KindFilters.SetEquals([WorkItemKind.Implementation]));

        html = await board.InvokeAsync("ChangeExplorer", "plans");
        Assert.Contains("Alpha agreed", html);
        Assert.DoesNotContain("Alpha draft", html);
        Assert.DoesNotContain("Beta agreed", html);
        html = await board.InvokeAsync("ChangePlanStatusFilters", Array.Empty<PlanStatus>());
        Assert.DoesNotContain("Alpha agreed", html);
    }

    [Fact]
    public async Task PlanNotification_UpdatesExplorerWithoutReplacingOpenEditor()
    {
        var planId = Guid.NewGuid();
        var plan = Plan(planId, "Original plan");
        await using var board = new Board(
            _ => Task.FromResult(Response([])),
            request => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/plans"
                ? PlansResponse([plan]) : PlanDetailResponse(plan)));
        await board.RenderAsync();
        await board.InvokeAsync("ChangeExplorer", "plans");
        await board.SelectPlanAsync(planId);
        plan = plan with { Title = "Updated plan", Version = 2, Revision = 2 };

        var html = await board.InvokeAsync("OnPlanChangesAsync", new[] { planId });

        Assert.Contains("Updated plan", html);
        Assert.Contains("Original plan", Inspector(html));
    }

    [Fact]
    public async Task Snapshot_EditingAnUnlistedPlanUpdatesItsTitleWithoutAddingItToTheList()
    {
        var edited = Plan(Guid.NewGuid(), "Edited plan");
        var discovered = Plan(Guid.NewGuid(), "Discovered plan");
        var item = Item(WorkItemStatus.Ready, planId: discovered.Id);
        var api = new CylonApiClient(new HttpClient(new Handler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.StartsWith("/api/plans/") ? PlanDetailResponse(discovered) : WorkItemResponse(item))))
            { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);

        snapshot.UpdateEditedPlan(edited);
        await snapshot.RefreshAsync([item.Id]);

        Assert.Equal("Edited plan", snapshot.PlanTitles[edited.Id]);
        Assert.Equal(discovered.Id, Assert.Single(snapshot.Plans).Id);
        Assert.Equal("Discovered plan", snapshot.PlanTitles[discovered.Id]);
    }

    [Fact]
    public async Task Snapshot_SupersededFullLoadCannotPublishItems()
    {
        var first = new TaskCompletionSource<HttpResponseMessage>();
        var count = 0;
        var oldItem = Item(WorkItemStatus.Ready, title: "Old");
        var newItem = Item(WorkItemStatus.Ready, title: "New");
        var api = new CylonApiClient(new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath == "/api/plans"
                ? Task.FromResult(PlansResponse([]))
                : Interlocked.Increment(ref count) == 1 ? first.Task : Task.FromResult(Response([newItem]))))
            { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);

        var older = snapshot.LoadAsync(null);
        var newer = await snapshot.LoadAsync(null);
        first.SetResult(Response([oldItem]));
        var superseded = await older;

        Assert.True(newer.Applied);
        Assert.False(superseded.Applied);
        Assert.Equal("New", Assert.Single(snapshot.Items).Title);
    }

    [Fact]
    public async Task Snapshot_SupersededFailureCannotReportAnError()
    {
        var first = new TaskCompletionSource<HttpResponseMessage>();
        var count = 0;
        var api = new CylonApiClient(new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath == "/api/plans"
                ? Task.FromResult(PlansResponse([]))
                : Interlocked.Increment(ref count) == 1 ? first.Task : Task.FromResult(Response([]))))
            { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);
        var older = snapshot.LoadAsync(null);
        Assert.True((await snapshot.LoadAsync(null)).Applied);
        first.SetException(new HttpRequestException("Old failure"));

        var result = await older;

        Assert.False(result.Applied);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task Snapshot_DistinguishesMissingSelectionFromFailedLookup(HttpStatusCode status, bool missing)
    {
        var api = new CylonApiClient(new HttpClient(new Handler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/plans" ? PlansResponse([]) :
            request.RequestUri.AbsolutePath == "/api/work-items" ? Response([]) : new HttpResponseMessage(status))))
            { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);

        var result = await snapshot.LoadAsync(Guid.NewGuid());

        Assert.True(result.Applied);
        Assert.Equal(missing, result.SelectionMissing);
        Assert.Equal(!missing, result.Error is not null);
    }

    [Fact]
    public async Task Snapshot_TargetedBatchKeepsSuccessesAroundFailure()
    {
        var first = Item(WorkItemStatus.Ready, title: "First");
        var last = Item(WorkItemStatus.Ready, title: "Last");
        var failed = Guid.NewGuid();
        var api = new CylonApiClient(new HttpClient(new Handler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith(first.Id.ToString()) ? WorkItemResponse(first) :
            request.RequestUri.AbsolutePath.EndsWith(last.Id.ToString()) ? WorkItemResponse(last) :
            new HttpResponseMessage(HttpStatusCode.InternalServerError)))) { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);

        var result = await snapshot.RefreshAsync([first.Id, failed, last.Id]);

        Assert.NotNull(result.Error);
        Assert.Equal(2, result.AppliedCount);
        Assert.Equal(2, snapshot.Items.Count);
    }

    [Fact]
    public async Task Snapshot_TargetedUpdatesDuringFullLoadKeepTheNewestVersion()
    {
        var original = Item(WorkItemStatus.Ready, title: "Original") with { Version = 1 };
        var updated = original with { Version = 3, Title = "Updated" };
        var older = original with { Version = 2, Title = "Older" };
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        var detailCount = 0;
        var api = new CylonApiClient(new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath == "/api/work-items" ? delayed.Task :
            Task.FromResult(request.RequestUri.AbsolutePath == "/api/plans" ? PlansResponse([]) :
                WorkItemResponse(Interlocked.Increment(ref detailCount) == 1 ? updated : older))))
            { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);

        var loading = snapshot.LoadAsync(null);
        await snapshot.RefreshAsync([original.Id]);
        await snapshot.RefreshAsync([original.Id]);
        delayed.SetResult(Response([original]));
        await loading;

        Assert.Equal("Updated", Assert.Single(snapshot.Items).Title);
        Assert.Equal("Updated", Assert.Single(snapshot.RelatedItems).Title);
    }

    [Fact]
    public async Task Snapshot_NewerFullLoadVersionWinsOverOverlappingTargetedUpdate()
    {
        var original = Item(WorkItemStatus.Ready, title: "Original") with { Version = 1 };
        var targeted = original with { Version = 2, Title = "Targeted" };
        var newest = original with { Version = 3, Title = "Newest" };
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        var api = new CylonApiClient(new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath == "/api/work-items" ? delayed.Task :
            Task.FromResult(request.RequestUri.AbsolutePath == "/api/plans" ? PlansResponse([]) : WorkItemResponse(targeted))))
            { BaseAddress = new Uri("http://localhost/") });
        var snapshot = new WorkItemSnapshot(api);

        var loading = snapshot.LoadAsync(null);
        await snapshot.RefreshAsync([original.Id]);
        delayed.SetResult(Response([newest]));
        await loading;

        Assert.Equal("Newest", Assert.Single(snapshot.Items).Title);
        Assert.Equal("Newest", Assert.Single(snapshot.RelatedItems).Title);
    }

    [Fact]
    public async Task Page_SelectionChangedDuringFullLoadRemainsSelected()
    {
        var first = Item(WorkItemStatus.Ready, title: "First");
        var second = Item(WorkItemStatus.Ready, title: "Second");
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        await using var board = new Board(_ => Task.FromResult(Response([first, second])));
        await board.RenderAsync();
        await board.InvokeAsync("SelectExplorerItem", first);
        board.Send = _ => delayed.Task;
        var pending = board.InvokeActionAsync("LoadAsync");
        await board.InvokeAsync("SelectExplorerItem", second);
        delayed.SetResult(Response([first, second]));
        await pending;

        Assert.Equal(second.Id, board.SelectedItem?.Id);
        Assert.Contains($"item={second.Id:D}", board.Navigation.Uri);
    }

    [Fact]
    public async Task PlanEditor_SavedTitleUpdatesExplorerWithoutRefresh()
    {
        var planId = Guid.NewGuid();
        var plan = Plan(planId, "Original title");
        var item = Item(WorkItemStatus.Ready, planId);
        var lists = 0;
        await using var board = new Board(
            _ => Task.FromResult(Response([item])),
            request =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/plans")
                {
                    lists++;
                    return Task.FromResult(PlansResponse([plan]));
                }
                if (request.Method == HttpMethod.Put)
                {
                    plan = plan with { Title = "Saved title" };
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                }
                return Task.FromResult(PlanDetailResponse(plan));
            });
        await board.RenderAsync();
        await board.SelectPlanAsync(planId);
        board.SetPlanEditorField("_titleDraft", "Saved title");

        var html = await board.InvokePlanEditorAsync("SaveTitleAsync");

        Assert.Contains("Open plan Saved title", html);
        Assert.Equal(1, lists);
    }

    [Fact]
    public async Task Summary_GroupsWorkItemsByIdleWorkingAndBlockedStatus()
    {
        await using var board = new Board(_ => Task.FromResult(Response([
            Item(WorkItemStatus.Backlog),
            Item(WorkItemStatus.Ready),
            Item(WorkItemStatus.Rejected),
            Item(WorkItemStatus.InProgress),
            Item(WorkItemStatus.AwaitingReview),
            Item(WorkItemStatus.Blocked),
            Item(WorkItemStatus.Done),
            Item(WorkItemStatus.Cancelled)
        ])));

        var html = await board.RenderAsync();

        Assert.Contains("6 MATCHING", html);
        Assert.Contains("8 TOTAL", html);
        Assert.Contains("data-status-count=\"idle\"", html);
        Assert.Contains("3 IDLE", html);
        Assert.Contains("data-status-count=\"working\"", html);
        Assert.Contains("2 WORKING", html);
        Assert.Contains("data-status-count=\"blocked\"", html);
        Assert.Contains("1 BLOCKED", html);
        Assert.DoesNotContain("data-status-count=\"cancelled\"", html);
    }

    [Fact]
    public async Task Board_PlanLoadFailureShowsErrorInsteadOfTreatingLinkedItemsAsUnplanned()
    {
        var planId = Guid.NewGuid();
        await using var board = new Board(
            _ => Task.FromResult(Response([Item(WorkItemStatus.Ready, planId)])),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = JsonContent.Create(new { title = "Plan list failed", code = "read_failed" })
            }));

        var html = await board.RenderAsync();

        Assert.Contains("Plan list failed", html);
        Assert.Contains("Retry", html);
        Assert.DoesNotContain("No plan", html);
        Assert.DoesNotContain("work-item-card", html);
    }

    [Fact]
    public async Task Board_MissingLinkedPlanShowsErrorInsteadOfTreatingItemAsUnplanned()
    {
        await using var board = new Board(
            _ => Task.FromResult(Response([Item(WorkItemStatus.Ready, Guid.NewGuid())])));

        var html = await board.RenderAsync();

        Assert.Contains("plan details for every linked work item", html);
        Assert.Contains("Retry", html);
        Assert.DoesNotContain("No plan", html);
    }

    [Fact]
    public async Task Board_InvalidPlanResponseShowsExplicitError()
    {
        await using var board = new Board(
            _ => Task.FromResult(Response([])),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{")
            }));

        var html = await board.RenderAsync();

        Assert.Contains("invalid work item or plan data", html);
        Assert.Contains("Retry", html);
    }

    [Fact]
    public async Task Hierarchy_RendersTreegridAriaAndExplorerMetadata()
    {
        var root = Item(WorkItemStatus.InProgress, title: "Hierarchy root");
        var child = Item(WorkItemStatus.Blocked, title: "Hierarchy child", parentId: root.Id);
        var grandchild = Item(WorkItemStatus.Done, title: "Hierarchy grandchild", parentId: child.Id);
        var sibling = Item(WorkItemStatus.Done, title: "Second root");
        await using var board = new Board(
            _ => Task.FromResult(Response([root, child, grandchild, sibling])),
            initialUri: "http://localhost/work-items?status=inProgress&status=blocked&status=done");

        var html = await board.RenderAsync();
        var row = TreeRow(html, root.Id);

        Assert.Contains("role=\"treegrid\"", html);
        Assert.Contains(">Work item<", html);
        Assert.Contains("aria-level=\"1\"", row);
        Assert.Contains("aria-posinset=\"1\"", row);
        Assert.Contains("aria-setsize=\"2\"", row);
        Assert.Contains("aria-expanded=\"false\"", row);
        Assert.Contains("aria-selected=\"false\"", row);
        Assert.Contains("data-status=\"inprogress\"", row);
        Assert.Contains("data-node-kind=\"branch\"", row);
        Assert.Contains("data-descendant-count=\"2\"", row);
        Assert.Contains(root.Id.ToString("N")[..8], row);
        Assert.DoesNotContain("Hierarchy child", html);

        html = await board.InvokeAsync("ExpandAllHierarchyAsync");
        var childRow = TreeRow(html, child.Id);
        var leafRow = TreeRow(html, grandchild.Id);
        var siblingRow = TreeRow(html, sibling.Id);
        Assert.Contains("data-status=\"blocked\"", childRow);
        Assert.Contains("data-descendant-count=\"1\"", childRow);
        Assert.Contains("data-status=\"done\"", leafRow);
        Assert.Contains("data-node-kind=\"leaf\"", leafRow);
        Assert.DoesNotContain("data-descendant-count", leafRow);
        Assert.Contains("data-node-kind=\"leaf\"", siblingRow);
    }

    [Fact]
    public async Task Workspace_RendersOnlyExplorerAndInspectorInHierarchyView()
    {
        var item = Item(WorkItemStatus.Ready, title: "Workspace item");
        await using var board = new Board(_ => Task.FromResult(Response([item])));

        var html = await board.RenderAsync();

        Assert.Contains("class=\"work-items-workspace\"", html);
        Assert.Contains("work-items-pane work-item-explorer", html);
        Assert.Contains("work-items-pane work-item-inspector-pane", html);
        Assert.DoesNotContain("work-item-branch-pane", html);
        Assert.True(
            html.IndexOf("work-item-explorer", StringComparison.Ordinal)
            < html.IndexOf("work-item-inspector-pane", StringComparison.Ordinal));

        html = await board.InvokeAsync("ChangeView", "board");

        Assert.DoesNotContain("work-items-workspace", html);
    }

    [Fact]
    public async Task Hierarchy_PlanGroupExpansionAndPlanSelectionUseSeparateControls()
    {
        var planId = Guid.NewGuid();
        var plan = Plan(planId, "Selectable plan") with
        {
            Body = "Plan body",
            Checklist = [new(Guid.NewGuid(), "Plan checklist item", false)]
        };
        var item = Item(WorkItemStatus.Ready, planId, "Linked item");
        var planDetailReads = 0;
        var storage = new FakeSessionStorage();
        await using var board = new Board(
            _ => Task.FromResult(Response([item])),
            request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/plans")
                    return Task.FromResult(PlansResponse([plan]));
                if (path == $"/api/plans/{planId:D}")
                {
                    planDetailReads++;
                    return Task.FromResult(PlanDetailResponse(plan));
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            },
            sessionStorage: storage);

        var html = await board.RenderAsync();

        Assert.Contains("aria-label=\"Collapse Selectable plan group\"", html);
        Assert.Contains("aria-label=\"Open plan Selectable plan\"", html);
        Assert.Equal(0, planDetailReads);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)planId);

        Assert.Equal(0, planDetailReads);
        Assert.DoesNotContain($"data-work-item-id=\"{item.Id:N}\"", html);

        html = await board.InvokeAsync("SelectPlanAsync", planId);

        Assert.Equal(1, planDetailReads);
        Assert.Contains("CONTENT · REVISION", Inspector(html));
        Assert.Contains("PLAN ACCEPTANCE", Inspector(html));
        Assert.Contains("CHECKLIST", Inspector(html));
        Assert.Contains("Plan body", Inspector(html));
        await board.InvokeAfterRenderAsync();
        Assert.Equal("#work-item-detail-panel", storage.StageFocusRequests[^1][0]);

        await board.InvokePlanEditorBackAsync();
        await board.InvokeAfterRenderAsync();
        Assert.Equal(".work-item-tree-row[tabindex='0']", storage.StageFocusRequests[^1][0]);
    }

    [Fact]
    public async Task Inspector_ShowsAssociatedPlanBeforeDescriptionAndOpensItsEditor()
    {
        var planId = Guid.NewGuid();
        var plan = Plan(planId, "Inspector plan") with { Body = "Inspector plan body" };
        var item = Item(WorkItemStatus.Ready, planId, "Linked work item");
        await using var board = new Board(
            _ => Task.FromResult(Response([item])),
            request => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/plans"
                ? PlansResponse([plan])
                : PlanDetailResponse(plan)));
        await board.RenderAsync();

        var html = await board.InvokeAsync("SelectExplorerItem", item);
        var inspector = Inspector(html);

        Assert.Contains("aria-label=\"Open plan Inspector plan\"", inspector);
        Assert.True(
            inspector.IndexOf("data-inspector-plan", StringComparison.Ordinal)
            < inspector.IndexOf("data-inspector-description", StringComparison.Ordinal));

        html = await board.OpenPlanFromInspectorAsync(planId);

        Assert.Contains("Inspector plan body", Inspector(html));
        Assert.DoesNotContain("data-inspector-plan", Inspector(html));

        html = await board.InvokePlanEditorBackAsync();

        Assert.Contains("Linked work item", Inspector(html));
        Assert.Contains($"item={item.Id:D}", board.Navigation.Uri);
    }

    [Fact]
    public async Task PlanInspector_PreservesDraftWhenExplorerNavigationIsCancelled()
    {
        var planId = Guid.NewGuid();
        var plan = Plan(planId, "Draft plan");
        var item = Item(WorkItemStatus.Ready, planId, "Navigation item");
        var storage = new FakeSessionStorage { ConfirmPlanNavigation = false };
        await using var board = new Board(
            _ => Task.FromResult(Response([item])),
            request => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/plans"
                ? PlansResponse([plan])
                : PlanDetailResponse(plan)),
            sessionStorage: storage);
        await board.RenderAsync();
        await board.SelectPlanAsync(planId);
        board.SetPlanEditorField("_contentEditing", true);
        board.SetPlanEditorField("_titleDraft", "Unsaved plan title");

        var html = await board.InvokeAsync("SelectExplorerItem", item);

        Assert.Equal(1, storage.PlanNavigationConfirmationRequests);
        Assert.Equal(planId, board.SelectedPlan?.Value.Id);
        Assert.Equal("Unsaved plan title", board.PlanEditorTitleDraft);
        Assert.Contains("Unsaved plan title", Inspector(html));

        storage.ConfirmPlanNavigation = true;
        html = await board.InvokeAsync("SelectExplorerItem", item);

        Assert.Equal(2, storage.PlanNavigationConfirmationRequests);
        Assert.Contains("Navigation item", Inspector(html));
        Assert.DoesNotContain("PLAN CONTENT", Inspector(html));
    }

    [Fact]
    public async Task PlanInspector_RequiresConfirmationBeforeSelectingAnotherPlan()
    {
        var firstPlanId = Guid.NewGuid();
        var secondPlanId = Guid.NewGuid();
        var plans = new[]
        {
            Plan(firstPlanId, "First plan"),
            Plan(secondPlanId, "Second plan")
        };
        var detailReads = new List<Guid>();
        var storage = new FakeSessionStorage { ConfirmPlanNavigation = false };
        await using var board = new Board(
            _ => Task.FromResult(Response([])),
            request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/plans")
                    return Task.FromResult(PlansResponse(plans));
                var id = Guid.Parse(path["/api/plans/".Length..]);
                detailReads.Add(id);
                return Task.FromResult(PlanDetailResponse(plans.Single(plan => plan.Id == id)));
            },
            sessionStorage: storage);
        await board.RenderAsync();
        await board.SelectPlanAsync(firstPlanId);
        board.SetPlanEditorField("_contentEditing", true);
        board.SetPlanEditorField("_bodyDraft", "Unsaved plan body");

        var html = await board.SelectPlanAsync(secondPlanId);

        Assert.Equal([firstPlanId], detailReads);
        Assert.Equal(firstPlanId, board.SelectedPlan?.Value.Id);
        Assert.Equal("Unsaved plan body", board.PlanEditorBodyDraft);
        Assert.Contains("First plan", Inspector(html));

        storage.ConfirmPlanNavigation = true;
        html = await board.SelectPlanAsync(secondPlanId);

        Assert.Equal([firstPlanId, secondPlanId], detailReads);
        Assert.Equal(secondPlanId, board.SelectedPlan?.Value.Id);
        Assert.Contains("Second plan", Inspector(html));
    }

    [Fact]
    public async Task Header_ShowsStatusCountsForAllItems()
    {
        await using var board = new Board(
            _ => Task.FromResult(Response(
            [
                Item(WorkItemStatus.Ready),
                Item(WorkItemStatus.Ready),
                Item(WorkItemStatus.InProgress),
                Item(WorkItemStatus.Blocked),
                Item(WorkItemStatus.Cancelled),
                Item(WorkItemStatus.Done)
            ])),
            initialUri: "http://localhost/work-items?status=done");

        var html = await board.RenderAsync();

        Assert.DoesNotContain("Explore · Decompose · Execute", html);
        Assert.Contains("1 MATCHING", html);
        Assert.Contains("6 TOTAL", html);
        Assert.Contains("2 IDLE", html);
        Assert.Contains("1 WORKING", html);
        Assert.Contains("1 BLOCKED", html);
    }

    [Fact]
    public async Task Explorer_SelectionOpensInspectorAndPersistsInUrl()
    {
        var root = Item(WorkItemStatus.Ready, title: "Branch root");
        var child = Item(WorkItemStatus.Backlog, title: "Branch child", parentId: root.Id);
        var other = Item(WorkItemStatus.Ready, title: "Other root");
        await using var board = new Board(
            _ => Task.FromResult(Response([root, child, other])));
        await board.RenderAsync();

        var html = await board.InvokeAsync("SelectExplorerItem", root);

        Assert.Contains($"branch={root.Id:D}", board.Navigation.Uri);
        Assert.Contains($"item={root.Id:D}", board.Navigation.Uri);
        Assert.Contains("aria-selected=\"true\"", TreeRow(html, root.Id));
        Assert.Contains("data-stage=\"inspector\"", html);
        Assert.Contains("role=\"complementary\"", html);
        Assert.Contains("Branch root", Inspector(html));

        html = await board.NavigateInspectorAsync(child);

        Assert.Contains($"branch={root.Id:D}", board.Navigation.Uri);
        Assert.Contains($"item={child.Id:D}", board.Navigation.Uri);
        Assert.Contains("aria-selected=\"true\"", TreeRow(html, root.Id));

        await using var restored = new Board(
            _ => Task.FromResult(Response([root, child, other])),
            initialUri: $"http://localhost/work-items?branch={root.Id:D}&item={child.Id:D}");
        html = await restored.RenderAsync();

        Assert.Contains("aria-selected=\"true\"", TreeRow(html, root.Id));
        Assert.Contains("role=\"complementary\"", html);
    }

    [Fact]
    public async Task Explorer_EnterOpensTheInspectorDirectly()
    {
        var root = Item(WorkItemStatus.Ready, title: "Enter root");
        await using var board = new Board(_ => Task.FromResult(Response([root])));
        await board.RenderAsync();

        var html = await board.InvokeAsync("HandleTreeKeyAsync", root.Id, new KeyboardEventArgs { Key = "Enter" });

        Assert.Contains($"branch={root.Id:D}", board.Navigation.Uri);
        Assert.Contains($"item={root.Id:D}", board.Navigation.Uri);
        Assert.Contains("data-stage=\"inspector\"", html);
        Assert.Contains("role=\"complementary\"", html);
    }

    [Fact]
    public async Task Workspace_SelectionOpensInspectorAndBackRestoresExplorerFocus()
    {
        var root = Item(WorkItemStatus.Ready, title: "Stage root");
        var storage = new FakeSessionStorage();
        await using var board = new Board(
            _ => Task.FromResult(Response([root])),
            initialUri: "http://localhost/work-items?view=tree",
            sessionStorage: storage);

        var html = await board.RenderAsync();
        Assert.Contains("data-stage=\"explorer\"", html);

        html = await board.InvokeAsync("SelectExplorerItem", root);
        Assert.Contains("data-stage=\"inspector\"", html);
        Assert.Contains("aria-label=\"Back to explorer\"", Inspector(html));
        await board.InvokeAfterRenderAsync();
        Assert.Equal(["#work-item-detail-panel"], storage.StageFocusRequests[^1]);

        html = await board.InvokeAsync("CloseDetails");
        Assert.Contains("data-stage=\"explorer\"", html);
        Assert.Contains($"branch={root.Id:D}", board.Navigation.Uri);
        await board.InvokeAfterRenderAsync();
        Assert.Equal($"#{WorkItemExplorer.TreeRowId(root.Id)}", storage.StageFocusRequests[^1][0]);
        Assert.Equal(root.Id, board.FocusedTreeItemId);
    }

    [Theory]
    [InlineData("?view=tree", "explorer")]
    [InlineData("?view=tree&branch={0}", "explorer")]
    [InlineData("?view=tree&branch={0}&item={1}", "inspector")]
    [InlineData("?view=tree&branch={0}&item={2}", "explorer")]
    [InlineData("?view=tree&branch={2}&item={2}", "explorer")]
    public async Task Workspace_DeepLinkOpensTheValidInspectorOrExplorer(string query, string stage)
    {
        var root = Item(WorkItemStatus.Ready, title: "Deep root");
        var child = Item(WorkItemStatus.Ready, title: "Deep child", parentId: root.Id);
        await using var board = new Board(
            request => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/work-items"
                ? Response([root, child])
                : new HttpResponseMessage(HttpStatusCode.NotFound)),
            initialUri: "http://localhost/work-items" + string.Format(query, root.Id, child.Id, Guid.NewGuid()));

        var html = await board.RenderAsync();

        Assert.Contains($"data-stage=\"{stage}\"", html);
    }

    [Fact]
    public async Task Inspector_CloseReturnsToExplorerAndRestoresFocusToTheSelectedTreeRow()
    {
        var root = Item(WorkItemStatus.Ready, title: "Close root");
        var child = Item(WorkItemStatus.Ready, title: "Close child", parentId: root.Id);
        var storage = new FakeSessionStorage();
        await using var board = new Board(
            _ => Task.FromResult(Response([root, child])),
            initialUri: $"http://localhost/work-items?view=tree&branch={root.Id:D}&item={child.Id:D}",
            sessionStorage: storage);
        await board.RenderAsync();
        await board.InvokePanelAfterRenderAsync();

        var html = await board.InvokeInspectorKeyAsync("Escape");
        await board.InvokeAfterRenderAsync();

        Assert.Contains("data-stage=\"explorer\"", html);
        Assert.DoesNotContain("item=", board.Navigation.Uri);
        Assert.False(storage.PanelConfigured);
        Assert.Null(storage.RestoredFocusItemId);
        Assert.Equal($"#{WorkItemExplorer.TreeRowId(root.Id)}", storage.StageFocusRequests[^1][0]);
    }

    [Theory]
    [InlineData(WorkItemDifficulty.Low, "Low")]
    [InlineData(WorkItemDifficulty.Medium, "Medium")]
    [InlineData(WorkItemDifficulty.High, "High")]
    [InlineData(WorkItemDifficulty.VeryHigh, "Very high")]
    [InlineData(null, "Unrated")]
    public async Task Inspector_ShowsDifficulty(WorkItemDifficulty? difficulty, string label)
    {
        var item = Item(WorkItemStatus.Ready) with { Difficulty = difficulty };
        await using var board = new Board(request => Task.FromResult(DetailsResponse(request, [item])));
        await board.RenderAsync();

        var inspector = Inspector(await board.InvokeAsync("SelectExplorerItem", item));

        var difficultyChip = Marked(inspector, "data-inspector-difficulty");
        Assert.Contains("Difficulty", difficultyChip);
        Assert.Contains($">{label}</span>", difficultyChip);
    }

    [Fact]
    public async Task Inspector_ShowsBreadcrumbStaticHierarchyAndSeparateDependencies()
    {
        var planId = Guid.NewGuid();
        var root = Item(WorkItemStatus.Ready, planId, "Inspector root");
        var parent = Item(WorkItemStatus.Ready, planId, "Inspector parent", root.Id);
        var dependency = Item(WorkItemStatus.Done, planId, "Inspector dependency");
        var selected = Item(WorkItemStatus.InProgress, planId, "Inspected item", parent.Id) with
        {
            Description = "Inspected description",
            Dependencies = [dependency.Id],
            VerificationCriteria = [new(Guid.NewGuid(), "Inspector criterion", VerificationMethod.Automated, null)]
        };
        var branchChild = Item(WorkItemStatus.Ready, planId, "Branch child", selected.Id);
        var grandchild = Item(WorkItemStatus.Backlog, planId, "Grandchild", branchChild.Id);
        var leafChild = Item(WorkItemStatus.Done, planId, "Leaf child", selected.Id);
        var dependent = Item(WorkItemStatus.Backlog, title: "Inspector dependent") with { Dependencies = [selected.Id] };
        var items = new[] { root, parent, dependency, selected, branchChild, grandchild, leafChild, dependent };
        await using var board = new Board(
            request => Task.FromResult(DetailsResponse(request, items)),
            _ => Task.FromResult(PlansResponse([Plan(planId, "Inspector plan")])));
        await board.RenderAsync();
        await board.InvokeAsync("SelectExplorerItem", root);

        var inspector = Inspector(await board.NavigateInspectorAsync(selected));

        Assert.Contains("All Work Items", Breadcrumb(inspector));
        Assert.Contains("Inspector root", Breadcrumb(inspector));
        Assert.Contains("Inspector parent", Breadcrumb(inspector));
        Assert.Contains("<h2 id=\"work-item-heading\"", inspector);
        Assert.Contains("In progress", Marked(inspector, "data-inspector-status"));
        Assert.Contains("Implementation", Marked(inspector, "data-inspector-kind"));
        Assert.Contains(selected.Id.ToString("N")[..8], Marked(inspector, "data-inspector-id"));
        Assert.Contains(">2</span>", Marked(inspector, "data-inspector-depth"));
        Assert.Contains("Inspected description", Marked(inspector, "data-inspector-description"));
        Assert.Contains("Inspector parent", InspectorRow(inspector, "data-inspector-parent-id", parent.Id));
        Assert.DoesNotContain("data-inspector-plan-row", inspector);
        Assert.DoesNotContain("Inspector root", Marked(inspector, "class=\"work-item-inspector-hierarchy-tree"));
        Assert.Contains("aria-current=\"true\"", Marked(inspector, "data-inspector-current"));
        Assert.Contains("work-item-inspector-tree-connector", inspector);
        Assert.DoesNotContain("Children (2)", inspector);
        Assert.Contains("1 item", InspectorRow(inspector, "data-inspector-child-id", branchChild.Id));
        Assert.Contains("0 items", InspectorRow(inspector, "data-inspector-child-id", leafChild.Id));
        Assert.DoesNotContain(grandchild.Title, inspector);
        Assert.DoesNotContain("Ancestry", inspector);
        Assert.Contains("Depends on", inspector);
        Assert.Contains("Required by", inspector);
        Assert.Contains("Inspector dependency", DependencyList(inspector, "depends-on"));
        Assert.Contains("Inspector dependent", DependencyList(inspector, "required-by"));
        Assert.Contains("Done", DependencyList(inspector, "depends-on"));
        Assert.Contains("Backlog", DependencyList(inspector, "required-by"));
        Assert.Contains("Inspector criterion", inspector);
        Assert.Contains("LIFECYCLE", inspector);
        Assert.DoesNotContain("Related", inspector);
        Assert.DoesNotContain("role=\"tab\"", inspector);
        Assert.DoesNotMatch("WI-\\d", inspector);

        inspector = Inspector(await board.NavigateInspectorAsync(root));

        Assert.Contains("data-inspector-plan-row", inspector);
        Assert.Contains(">0</span>", Marked(inspector, "data-inspector-depth"));
        Assert.Contains("aria-current=\"true\"", inspector);

        inspector = Inspector(await board.NavigateInspectorAsync(dependent));
        Assert.DoesNotContain("data-inspector-plan-row", inspector);
        Assert.DoesNotContain("data-inspector-parent", inspector);

        Assert.Contains("Inspected item", DependencyList(inspector, "depends-on"));
        Assert.Contains("No work items depend on this item.", DependencyList(inspector, "required-by"));
        Assert.DoesNotContain("Relationships", inspector);
    }

    [Fact]
    public async Task Inspector_ChildAndAncestorNavigationKeepsExplorerSelection()
    {
        var root = Item(WorkItemStatus.Ready, title: "Navigation root");
        var selected = Item(WorkItemStatus.Ready, title: "Navigation item", parentId: root.Id);
        var child = Item(WorkItemStatus.Ready, title: "Navigation child", parentId: selected.Id);
        var items = new[] { root, selected, child };
        await using var board = new Board(request => Task.FromResult(DetailsResponse(request, items)));
        await board.RenderAsync();
        await board.InvokeAsync("SelectExplorerItem", root);
        await board.NavigateInspectorAsync(selected);

        var html = await board.NavigateInspectorAsync(child);

        Assert.Equal(child.Id, board.SelectedItem?.Id);
        Assert.Contains($"item={child.Id:D}", board.Navigation.Uri);
        Assert.Contains($"branch={root.Id:D}", board.Navigation.Uri);
        Assert.Contains("Navigation root", TreeRow(html, root.Id));
        Assert.Contains("Navigation child", Inspector(html));

        html = await board.NavigateInspectorAsync(root);

        Assert.Equal(root.Id, board.SelectedItem?.Id);
        Assert.Contains($"branch={root.Id:D}", board.Navigation.Uri);
        Assert.Contains("Navigation root", Inspector(html));
    }

    [Fact]
    public async Task Inspector_DependencyListsShowUnknownIdsAndMeaningfulStates()
    {
        var unknownDependencyId = Guid.NewGuid();
        var selected = Item(WorkItemStatus.Ready, title: "Unknown dependency item") with
        {
            Dependencies = [unknownDependencyId]
        };
        var dependent = Item(WorkItemStatus.Blocked, title: "Dependent item") with
        {
            Dependencies = [selected.Id]
        };
        var empty = Item(WorkItemStatus.Ready, title: "No dependencies");
        var items = new[] { selected, dependent, empty };
        await using var board = new Board(request => Task.FromResult(DetailsResponse(request, items)));
        await board.RenderAsync();

        var inspector = Inspector(await board.NavigateInspectorAsync(selected));
        Assert.Contains(unknownDependencyId.ToString("D"), DependencyList(inspector, "depends-on"));
        Assert.Contains("Dependent item", DependencyList(inspector, "required-by"));

        inspector = Inspector(await board.NavigateInspectorAsync(empty));
        Assert.Contains("No dependencies.", DependencyList(inspector, "depends-on"));
        Assert.Contains("No work items depend on this item.", DependencyList(inspector, "required-by"));

        await using var unavailable = new Board(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        await unavailable.RenderAsync();
        inspector = Inspector(await unavailable.InvokeAsync("SelectExplorerItem", selected));
        Assert.Contains("Related work items are unavailable.", inspector);
        Assert.Contains("Dependency items are unavailable.", DependencyList(inspector, "depends-on"));
        Assert.Contains("Items that depend on this item are unavailable.", DependencyList(inspector, "required-by"));
    }

    [Fact]
    public async Task Inspector_AddChildAndLifecycleControlsSendMutationsForTheInspectedItem()
    {
        var parent = Item(WorkItemStatus.Backlog, title: "Inspector parent");
        var child = Item(WorkItemStatus.Backlog, title: "Inspector new child", parentId: parent.Id);
        var created = false;
        var posts = new List<(string Path, string? IfMatch)>();
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts.Add((request.RequestUri!.AbsolutePath, request.Headers.IfMatch.SingleOrDefault()?.ToString()));
                if (request.RequestUri.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal))
                {
                    created = true;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new { ids = new[] { child.Id } })
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            return Task.FromResult(DetailsResponse(request, created ? [parent, child] : [parent]));
        });
        await board.RenderAsync();
        var html = await board.InvokeAsync("SelectExplorerItem", parent);

        Assert.Contains("id=\"work-item-inspector-add-child\" hidden", Inspector(html));
        Assert.Contains("aria-expanded=\"false\"", Inspector(html));

        html = await board.InvokePanelAsync("ToggleAddChild");

        Assert.DoesNotContain("id=\"work-item-inspector-add-child\" hidden", Inspector(html));
        Assert.Contains("aria-expanded=\"true\"", Inspector(html));

        html = await board.CreateChildAsync("Inspector new child");

        Assert.Equal(($"/api/work-items/{parent.Id:D}/decomposition", "\"1\""), posts[0]);
        Assert.Contains("work-item-inspector-tree-connector", Inspector(html));
        Assert.Contains($"data-inspector-child-id=\"{child.Id:N}\"", Inspector(html));

        await board.InvokeLifecycleAsync("MarkReadyAsync");

        Assert.Equal(($"/api/work-items/{parent.Id:D}/ready", "\"1\""), posts[1]);
    }

    [Fact]
    public async Task Hierarchy_RendersSixLevelTreeWithMatchingIndentationAndAriaLevel()
    {
        var items = new List<WorkItemReadModel>();
        Guid? parentId = null;
        for (var depth = 0; depth < 6; depth++)
        {
            var item = Item(
                WorkItemStatus.Ready,
                title: $"Depth {depth}",
                parentId: parentId);
            items.Add(item);
            parentId = item.Id;
        }

        await using var board = new Board(_ => Task.FromResult(Response(items.ToArray())));
        foreach (var item in items.Take(items.Count - 1))
            board.State.SetExpanded(item.Id, true);

        var html = await board.RenderAsync();
        var deepestRow = TreeRow(html, items[^1].Id);

        Assert.Contains("data-depth=\"5\"", deepestRow);
        Assert.Contains("aria-level=\"6\"", deepestRow);
        Assert.Contains("style=\"--tree-depth:5\"", deepestRow);
    }

    [Fact]
    public async Task Hierarchy_RendersTreeCharactersForSiblingsAndAncestors()
    {
        var root = Item(WorkItemStatus.Ready, title: "Root");
        var first = Item(WorkItemStatus.Ready, title: "First", parentId: root.Id);
        var firstChild = Item(WorkItemStatus.Ready, title: "First child", parentId: first.Id);
        var firstLastChild = Item(WorkItemStatus.Ready, title: "First last child", parentId: first.Id);
        var last = Item(WorkItemStatus.Ready, title: "Last", parentId: root.Id);
        var lastChild = Item(WorkItemStatus.Ready, title: "Last child", parentId: last.Id);
        await using var board = new Board(_ => Task.FromResult(Response(
            [root, first, firstChild, firstLastChild, last, lastChild])));
        board.State.SetExpanded(root.Id, true);
        board.State.SetExpanded(first.Id, true);
        board.State.SetExpanded(last.Id, true);

        var html = await board.RenderAsync();

        Assert.Equal("", TreeConnectors(html, root.Id));
        Assert.Equal("├", TreeConnectors(html, first.Id));
        Assert.Equal("│├", TreeConnectors(html, firstChild.Id));
        Assert.Equal("│└", TreeConnectors(html, firstLastChild.Id));
        Assert.Equal("└", TreeConnectors(html, last.Id));
        Assert.Equal(" └", TreeConnectors(html, lastChild.Id));
    }

    [Fact]
    public async Task Hierarchy_TreeCharactersFollowFilteredSiblings()
    {
        var root = Item(WorkItemStatus.Ready, title: "Root");
        var hidden = Item(WorkItemStatus.Ready, title: "Hidden", parentId: root.Id);
        var match = Item(WorkItemStatus.Done, title: "Match", parentId: root.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([root, hidden, match])),
            initialUri: "http://localhost/work-items?status=done");
        board.State.SetExpanded(root.Id, true);

        var html = await board.RenderAsync();

        Assert.DoesNotContain($"id=\"work-item-tree-row-{hidden.Id:N}\"", html);
        Assert.Equal("└", TreeConnectors(html, match.Id));
    }

    [Fact]
    public async Task Hierarchy_SearchFindsWorkItemByDisplayedShortId()
    {
        var item = Item(WorkItemStatus.Ready, title: "Identifier-only match") with
        {
            Id = Guid.Parse("abcdef12-3456-4789-8abc-def012345678"),
            Description = "No identifier appears in this description."
        };
        var shortId = item.Id.ToString("N")[..8];
        await using var board = new Board(_ => Task.FromResult(Response([item])));

        var initialHtml = await board.RenderAsync();
        Assert.Contains(shortId, initialHtml);
        Assert.Contains(item.Title, initialHtml);

        var filteredHtml = await board.InvokeAsync("ChangeSearchAsync", shortId);

        Assert.Contains("1 MATCHING", filteredHtml);
        Assert.Contains(shortId, filteredHtml);
        Assert.Contains(item.Title, filteredHtml);
    }

    [Fact]
    public async Task Hierarchy_SearchExpandsNestedShortIdMatchPathAndRestoresCollapsedState()
    {
        var root = Item(WorkItemStatus.Ready, title: "Collapsed root");
        var parent = Item(WorkItemStatus.Ready, title: "Collapsed parent", parentId: root.Id);
        var match = Item(WorkItemStatus.Ready, title: "Nested ID match", parentId: parent.Id) with
        {
            Id = Guid.Parse("fedcba98-7654-4321-8765-43210fedcba9"),
            Description = "No identifier appears in this description."
        };
        var shortId = match.Id.ToString("N")[..8];
        await using var board = new Board(
            _ => Task.FromResult(Response([root, parent, match])));
        await board.RenderAsync();

        var filteredHtml = await board.InvokeAsync("ChangeSearchAsync", shortId);

        Assert.Contains("1 MATCHING", filteredHtml);
        Assert.Contains(match.Title, filteredHtml);
        Assert.Contains("aria-expanded=\"true\"", TreeRow(filteredHtml, root.Id));
        Assert.Contains("aria-expanded=\"true\"", TreeRow(filteredHtml, parent.Id));
        Assert.False(board.State.IsExpanded(root.Id));
        Assert.False(board.State.IsExpanded(parent.Id));

        var clearedHtml = await board.InvokeAsync("ChangeSearchAsync", "");

        Assert.DoesNotContain(match.Title, clearedHtml);
        Assert.False(board.State.IsExpanded(root.Id));
        Assert.False(board.State.IsExpanded(parent.Id));
    }

    [Fact]
    public async Task Hierarchy_RightArrowNavigatesIntoSearchExpandedAncestorWithoutChangingSavedState()
    {
        var root = Item(WorkItemStatus.Ready, title: "Collapsed root");
        var parent = Item(WorkItemStatus.Ready, title: "Collapsed parent", parentId: root.Id);
        var match = Item(WorkItemStatus.Ready, title: "Nested ID match", parentId: parent.Id) with
        {
            Id = Guid.Parse("fedcba98-7654-4321-8765-43210fedcba9"),
            Description = "No identifier appears in this description."
        };
        var shortId = match.Id.ToString("N")[..8];
        await using var board = new Board(
            _ => Task.FromResult(Response([root, parent, match])));
        await board.RenderAsync();
        var html = await board.InvokeAsync("ChangeSearchAsync", shortId);

        Assert.Contains("aria-expanded=\"true\"", TreeRow(html, root.Id));
        Assert.False(board.State.IsExpanded(root.Id));

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", root.Id, new KeyboardEventArgs { Key = "ArrowRight" });

        Assert.Equal(parent.Id, board.FocusedTreeItemId);
        Assert.False(board.State.IsExpanded(root.Id));
        Assert.Contains(match.Title, html);
    }

    [Fact]
    public async Task Hierarchy_SearchExpandedBranchUsesEffectiveStateForIconAndClickToggle()
    {
        var root = Item(WorkItemStatus.Ready, title: "Collapsed root");
        var parent = Item(WorkItemStatus.Ready, title: "Collapsed parent", parentId: root.Id);
        var match = Item(WorkItemStatus.Ready, title: "Nested ID match", parentId: parent.Id) with
        {
            Id = Guid.Parse("fedcba98-7654-4321-8765-43210fedcba9"),
            Description = "No identifier appears in this description."
        };
        var shortId = match.Id.ToString("N")[..8];
        await using var board = new Board(
            _ => Task.FromResult(Response([root, parent, match])));
        await board.RenderAsync();
        var html = await board.InvokeAsync("ChangeSearchAsync", shortId);

        var expander = TreeExpander(html, root.Id);
        Assert.Contains("aria-expanded=\"true\"", expander);
        Assert.Contains("aria-label=\"Collapse Collapsed root\"", expander);
        Assert.Contains("⌄", expander);

        html = await board.InvokeAsync("ToggleTreeItem", root.Id, true);

        expander = TreeExpander(html, root.Id);
        Assert.Contains("aria-expanded=\"false\"", expander);
        Assert.Contains("aria-label=\"Expand Collapsed root\"", expander);
        Assert.Contains("›", expander);
        Assert.DoesNotContain(parent.Title, html);
        Assert.False(board.State.IsExpanded(root.Id));

        html = await board.InvokeAsync("ToggleTreeItem", root.Id, false);

        expander = TreeExpander(html, root.Id);
        Assert.Contains("aria-expanded=\"true\"", expander);
        Assert.Contains("⌄", expander);
        Assert.Contains(match.Title, html);
    }

    [Fact]
    public async Task Hierarchy_UrlSearchChangeClearsCollapsedSearchExpandedAncestors()
    {
        var root = Item(WorkItemStatus.Ready, title: "Shared root");
        var parent = Item(WorkItemStatus.Ready, title: "Shared parent", parentId: root.Id);
        var alpha = Item(WorkItemStatus.Ready, title: "Alpha nested match", parentId: parent.Id);
        var beta = Item(WorkItemStatus.Ready, title: "Beta nested match", parentId: parent.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([root, parent, alpha, beta])));
        await board.RenderAsync();
        var html = await board.InvokeAsync("ChangeSearchAsync", "Alpha");
        Assert.Contains(alpha.Title, html);

        html = await board.InvokeAsync("ToggleTreeItem", root.Id, true);
        Assert.DoesNotContain(alpha.Title, html);

        html = await board.InvokeAsync(
            "HandleLocationChanged",
            null,
            new LocationChangedEventArgs("http://localhost/work-items?search=Beta", false));

        Assert.Equal("Beta", board.State.Context.SearchText);
        Assert.Contains("aria-expanded=\"true\"", TreeRow(html, root.Id));
        Assert.Contains(beta.Title, html);
        Assert.False(board.State.IsExpanded(root.Id));
    }

    [Fact]
    public async Task Hierarchy_ExpandAllAndCollapseAllApplyOnlyToFilteredScope()
    {
        var firstPlan = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var secondPlan = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var unrelatedPlan = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var unrelatedRoot = Item(WorkItemStatus.Ready, unrelatedPlan, "Unrelated root");
        var unrelatedChild = Item(WorkItemStatus.Ready, unrelatedPlan, "Unrelated child", parentId: unrelatedRoot.Id);
        var matchingRoot = Item(WorkItemStatus.Ready, firstPlan, "Matching root");
        var matchingChild = Item(WorkItemStatus.Ready, firstPlan, "Scoped child A", parentId: matchingRoot.Id);
        var secondMatchingRoot = Item(WorkItemStatus.Ready, secondPlan, "Second matching root");
        var secondMatchingChild = Item(WorkItemStatus.Ready, secondPlan, "Scoped child B", parentId: secondMatchingRoot.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([
                unrelatedRoot,
                unrelatedChild,
                matchingRoot,
                matchingChild,
                secondMatchingRoot,
                secondMatchingChild
            ])),
            _ => Task.FromResult(PlansResponse([
                Plan(firstPlan, "First plan"),
                Plan(secondPlan, "Second plan"),
                Plan(unrelatedPlan, "Unrelated plan")
            ])));
        await board.RenderAsync();
        var html = await board.InvokeAsync("ChangeSearchAsync", "Scoped child");

        Assert.Contains("Expand all", html);
        Assert.Contains("Collapse all", html);

        html = await board.InvokeAsync("ExpandAllHierarchyAsync");

        Assert.True(board.State.IsExpanded(matchingRoot.Id));
        Assert.True(board.State.IsExpanded(secondMatchingRoot.Id));
        Assert.False(board.State.IsExpanded(unrelatedRoot.Id));
        Assert.Contains(matchingChild.Title, html);
        Assert.Contains(secondMatchingChild.Title, html);

        board.State.SetExpanded(unrelatedRoot.Id, true);
        Assert.True(board.State.IsExpanded(unrelatedRoot.Id));
        html = await board.InvokeAsync("CollapseAllHierarchy");

        Assert.False(board.State.IsExpanded(matchingRoot.Id));
        Assert.False(board.State.IsExpanded(secondMatchingRoot.Id));
        Assert.True(board.State.IsExpanded(unrelatedRoot.Id));
        Assert.DoesNotContain(matchingChild.Title, html);
        Assert.DoesNotContain(secondMatchingChild.Title, html);
        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)firstPlan);
        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)secondPlan);
        Assert.Contains("aria-expanded=\"false\"", TreeRow(html, matchingRoot.Id));
        Assert.Contains("aria-expanded=\"false\"", TreeRow(html, secondMatchingRoot.Id));

        html = await board.InvokeAsync("ExpandAllHierarchyAsync");
        Assert.Contains(matchingChild.Title, html);
        Assert.Contains(secondMatchingChild.Title, html);
        html = await board.InvokeAsync("CollapseAllHierarchy");
        Assert.DoesNotContain(matchingChild.Title, html);
        Assert.DoesNotContain(secondMatchingChild.Title, html);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)firstPlan);
        html = await board.InvokeAsync("ChangeSearchAsync", "Scoped child A");
        Assert.Contains(matchingChild.Title, html);
        Assert.Contains("aria-expanded=\"true\"", TreeRow(html, matchingRoot.Id));
        Assert.False(board.State.IsExpanded(matchingRoot.Id));

        html = await board.InvokeAsync("ChangeSearchAsync", "");
        Assert.DoesNotContain(matchingChild.Title, html);
        Assert.DoesNotContain(secondMatchingChild.Title, html);
        Assert.Contains(unrelatedChild.Title, html);
        Assert.True(board.State.IsExpanded(unrelatedRoot.Id));
    }

    [Fact]
    public async Task Hierarchy_CollapseAllSuppressesNestedSearchExpansionUntilReopened()
    {
        var root = Item(WorkItemStatus.Ready, title: "Root");
        var parent = Item(WorkItemStatus.Ready, title: "Parent", parentId: root.Id);
        var match = Item(WorkItemStatus.Ready, title: "Nested match", parentId: parent.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([root, parent, match])));
        await board.RenderAsync();
        var html = await board.InvokeAsync("ChangeSearchAsync", "Nested");
        Assert.Contains(match.Title, html);

        html = await board.InvokeAsync("CollapseAllHierarchy");
        Assert.DoesNotContain(parent.Title, html);
        Assert.DoesNotContain(match.Title, html);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (object?)null);
        html = await board.InvokeAsync("ToggleTreeItem", root.Id, false);
        Assert.Contains(parent.Title, html);
        Assert.Contains("aria-expanded=\"false\"", TreeRow(html, parent.Id));
        Assert.DoesNotContain(match.Title, html);

        html = await board.InvokeAsync("ExpandAllHierarchyAsync");
        Assert.Contains(match.Title, html);
    }

    [Fact]
    public async Task Hierarchy_ExpandAllDoesNotRequestConfirmationAtRowThreshold()
    {
        var items = new WorkItemReadModel[200];
        for (var index = 0; index < items.Length; index++)
        {
            Guid? parentId = index == 0 ? null : items[index - 1].Id;
            items[index] = Item(WorkItemStatus.Ready, title: $"Threshold row {index}", parentId: parentId);
        }

        var sessionStorage = new FakeSessionStorage();
        await using var board = new Board(
            _ => Task.FromResult(Response(items)),
            sessionStorage: sessionStorage);
        await board.RenderAsync();

        var html = await board.InvokeAsync("ExpandAllHierarchyAsync");

        Assert.Equal(0, sessionStorage.ExpandAllConfirmationRequests);
        Assert.True(board.State.IsExpanded(items[0].Id));
        Assert.Contains(items[^1].Title, html);
    }

    [Fact]
    public async Task Hierarchy_ExpandAllRequestsConfirmationAboveRowThreshold()
    {
        var items = new WorkItemReadModel[201];
        for (var index = 0; index < items.Length; index++)
        {
            Guid? parentId = index == 0 ? null : items[index - 1].Id;
            items[index] = Item(WorkItemStatus.Ready, title: $"Threshold row {index}", parentId: parentId);
        }

        var sessionStorage = new FakeSessionStorage { ConfirmExpandAll = false };
        await using var board = new Board(
            _ => Task.FromResult(Response(items)),
            sessionStorage: sessionStorage);
        await board.RenderAsync();

        var html = await board.InvokeAsync("ExpandAllHierarchyAsync");

        Assert.Equal(1, sessionStorage.ExpandAllConfirmationRequests);
        Assert.Contains("201 work-item rows", sessionStorage.ExpandAllConfirmationMessage);
        Assert.False(board.State.IsExpanded(items[0].Id));
        Assert.DoesNotContain(items[1].Title, html);

        sessionStorage.ConfirmExpandAll = true;
        html = await board.InvokeAsync("ExpandAllHierarchyAsync");

        Assert.Equal(2, sessionStorage.ExpandAllConfirmationRequests);
        Assert.True(board.State.IsExpanded(items[0].Id));
        Assert.Contains(items[^1].Title, html);
    }

    [Fact]
    public async Task Hierarchy_PlanGroupsCollapseAndRestoreTheirTreeRows()
    {
        var planId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var item = Item(WorkItemStatus.Ready, planId, "Planned hierarchy item");
        await using var board = new Board(
            _ => Task.FromResult(Response([item])),
            _ => Task.FromResult(PlansResponse([Plan(planId, "Operations plan")])));
        var html = await board.RenderAsync();

        Assert.Contains("Operations plan", html);
        Assert.Contains(item.Title, html);
        AssertHierarchyGroupExpanded(html, planId, true);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)planId);

        AssertHierarchyGroupExpanded(html, planId, false);
        Assert.DoesNotContain(item.Title, html);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)planId);

        AssertHierarchyGroupExpanded(html, planId, true);
        Assert.Contains(item.Title, html);
    }

    [Fact]
    public async Task Hierarchy_FiltersRetainMatchingPlanGroupsAndNoPlanGroup()
    {
        var firstPlan = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var secondPlan = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var retiredPlan = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var items = new[]
        {
            Item(WorkItemStatus.Ready, firstPlan, "First matching item"),
            Item(WorkItemStatus.Ready, secondPlan, "Second matching item"),
            Item(WorkItemStatus.Ready, null, "Unplanned matching item"),
            Item(WorkItemStatus.Done, retiredPlan, "Done retired-plan item")
        };
        await using var board = new Board(
            _ => Task.FromResult(Response(items)),
            _ => Task.FromResult(PlansResponse([
                Plan(firstPlan, "First plan"),
                Plan(secondPlan, "Second plan"),
                Plan(retiredPlan, "Retired plan")
            ])),
            initialUri: $"http://localhost/work-items?plan={retiredPlan:D}");

        var html = await board.RenderAsync();

        Assert.Contains("First plan", html);
        Assert.Contains("Second plan", html);
        Assert.Contains("No plan", html);
        Assert.DoesNotContain("Retired plan", html);
        Assert.DoesNotContain("Plan filter", html);
        Assert.DoesNotContain("plan=", board.Navigation.Uri);

        html = await board.InvokeAsync("ChangeSearchAsync", "matching");

        Assert.Contains("First plan", html);
        Assert.Contains("Second plan", html);
        Assert.Contains("No plan", html);
        Assert.DoesNotContain("plan=", board.Navigation.Uri);
    }

    [Fact]
    public async Task Hierarchy_PlanGroupsExpandIndependentlyAndHideTheirRows()
    {
        var firstPlan = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var secondPlan = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var firstRoot = Item(WorkItemStatus.Ready, firstPlan, "First plan root");
        var firstChild = Item(WorkItemStatus.Backlog, firstPlan, "First plan child", parentId: firstRoot.Id);
        var secondRoot = Item(WorkItemStatus.Ready, secondPlan, "Second plan root");
        var secondChild = Item(WorkItemStatus.Backlog, secondPlan, "Second plan child", parentId: secondRoot.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([firstRoot, firstChild, secondRoot, secondChild])),
            _ => Task.FromResult(PlansResponse([
                Plan(firstPlan, "First plan"),
                Plan(secondPlan, "Second plan")
            ])));
        var html = await board.RenderAsync();
        Assert.Contains(firstRoot.Title, html);
        Assert.Contains(secondRoot.Title, html);
        Assert.DoesNotContain(firstChild.Title, html);
        Assert.DoesNotContain(secondChild.Title, html);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)firstPlan);

        AssertHierarchyGroupExpanded(html, firstPlan, false);
        AssertHierarchyGroupExpanded(html, secondPlan, true);
        Assert.DoesNotContain(firstRoot.Title, html);
        Assert.Contains(secondRoot.Title, html);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)secondPlan);

        AssertHierarchyGroupExpanded(html, firstPlan, false);
        AssertHierarchyGroupExpanded(html, secondPlan, false);
        Assert.DoesNotContain(firstRoot.Title, html);
        Assert.DoesNotContain(secondRoot.Title, html);

        html = await board.InvokeAsync("ToggleHierarchyGroup", (Guid?)firstPlan);

        AssertHierarchyGroupExpanded(html, firstPlan, true);
        AssertHierarchyGroupExpanded(html, secondPlan, false);
        Assert.Contains(firstRoot.Title, html);
        Assert.DoesNotContain(secondRoot.Title, html);
        Assert.DoesNotContain(firstChild.Title, html);
        Assert.DoesNotContain(secondChild.Title, html);
    }

    [Fact]
    public async Task Hierarchy_KeyboardExpandsAndCollapsesBranchesIndependently()
    {
        var firstRoot = Item(WorkItemStatus.Ready, title: "First root");
        var firstChild = Item(WorkItemStatus.Backlog, title: "First child", parentId: firstRoot.Id);
        var secondRoot = Item(WorkItemStatus.Ready, title: "Second root");
        var secondChild = Item(WorkItemStatus.Backlog, title: "Second child", parentId: secondRoot.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([firstRoot, firstChild, secondRoot, secondChild])));
        var html = await board.RenderAsync();

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", firstRoot.Id, new KeyboardEventArgs { Key = "ArrowRight" });

        Assert.True(board.State.IsExpanded(firstRoot.Id));
        Assert.False(board.State.IsExpanded(secondRoot.Id));
        Assert.Contains("First child", html);
        Assert.DoesNotContain("Second child", html);
        Assert.Contains("aria-expanded=\"false\"", TreeRow(html, secondRoot.Id));

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", firstRoot.Id, new KeyboardEventArgs { Key = "ArrowLeft" });

        Assert.False(board.State.IsExpanded(firstRoot.Id));
        Assert.DoesNotContain("First child", html);
    }

    [Fact]
    public async Task Hierarchy_KeyboardNavigationMovesBetweenVisibleChildrenAndParents()
    {
        var root = Item(WorkItemStatus.Ready, title: "Navigation root");
        var firstChild = Item(WorkItemStatus.Backlog, title: "First child", parentId: root.Id);
        var grandchild = Item(WorkItemStatus.Backlog, title: "Grandchild", parentId: firstChild.Id);
        var secondChild = Item(WorkItemStatus.Backlog, title: "Second child", parentId: root.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([root, firstChild, grandchild, secondChild])));
        var html = await board.RenderAsync();

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", root.Id, new KeyboardEventArgs { Key = "ArrowRight" });
        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", root.Id, new KeyboardEventArgs { Key = "ArrowRight" });
        Assert.Equal(firstChild.Id, board.FocusedTreeItemId);

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", firstChild.Id, new KeyboardEventArgs { Key = "ArrowRight" });
        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", firstChild.Id, new KeyboardEventArgs { Key = "ArrowRight" });
        Assert.Contains("Grandchild", html);
        Assert.Equal(grandchild.Id, board.FocusedTreeItemId);

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", grandchild.Id, new KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.Equal(firstChild.Id, board.FocusedTreeItemId);

        await board.InvokeAsync(
            "HandleTreeKeyAsync", firstChild.Id, new KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.False(board.State.IsExpanded(firstChild.Id));
        await board.InvokeAsync(
            "HandleTreeKeyAsync", firstChild.Id, new KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.Equal(root.Id, board.FocusedTreeItemId);
    }

    [Fact]
    public async Task Hierarchy_KeyboardNavigationSupportsVerticalAndBoundaryKeysWithRovingTabIndex()
    {
        var root = Item(WorkItemStatus.Ready, title: "First root");
        var child = Item(WorkItemStatus.Backlog, title: "First child", parentId: root.Id);
        var grandchild = Item(WorkItemStatus.Backlog, title: "Grandchild", parentId: child.Id);
        var secondRoot = Item(WorkItemStatus.Ready, title: "Second root");
        var secondChild = Item(WorkItemStatus.Backlog, title: "Second child", parentId: secondRoot.Id);
        var items = new[] { root, child, grandchild, secondRoot, secondChild };
        await using var board = new Board(_ => Task.FromResult(Response(items)));
        board.State.SetExpanded(root.Id, true);
        board.State.SetExpanded(child.Id, true);
        board.State.SetExpanded(secondRoot.Id, true);

        var html = await board.RenderAsync();

        Assert.Contains("aria-level=\"1\"", TreeRow(html, root.Id));
        Assert.Contains("aria-level=\"2\"", TreeRow(html, child.Id));
        Assert.Contains("aria-level=\"3\"", TreeRow(html, grandchild.Id));
        Assert.Contains("tabindex=\"0\"", TreeRow(html, root.Id));
        Assert.Contains("tabindex=\"-1\"", TreeRow(html, child.Id));

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", root.Id, new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal(child.Id, board.FocusedTreeItemId);
        Assert.Contains("tabindex=\"0\"", TreeRow(html, child.Id));

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", child.Id, new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal(grandchild.Id, board.FocusedTreeItemId);

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", grandchild.Id, new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal(child.Id, board.FocusedTreeItemId);

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", child.Id, new KeyboardEventArgs { Key = "Home" });
        Assert.Equal(root.Id, board.FocusedTreeItemId);

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", root.Id, new KeyboardEventArgs { Key = "End" });
        Assert.Equal(secondChild.Id, board.FocusedTreeItemId);

        html = await board.InvokeAsync(
            "HandleTreeKeyAsync", secondChild.Id, new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal(secondRoot.Id, board.FocusedTreeItemId);
        Assert.Contains("tabindex=\"0\"", TreeRow(html, secondRoot.Id));
        Assert.Contains("tabindex=\"-1\"", TreeRow(html, secondChild.Id));
    }

    [Fact]
    public async Task Hierarchy_EnterSelectsTheRowAndOpensDetailsWithoutLosingContext()
    {
        var selected = Item(WorkItemStatus.Ready, title: "Selected hierarchy item");
        await using var board = new Board(
            request => Task.FromResult(PageResponse(request, selected)),
            initialUri: "http://localhost/work-items?view=tree&search=Selected");
        await board.RenderAsync();

        var html = await board.InvokeAsync(
            "HandleTreeKeyAsync", selected.Id, new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);
        Assert.Equal("tree", board.State.Context.View);
        Assert.Equal("Selected", board.State.Context.SearchText);
        Assert.DoesNotContain("view=tree", board.Navigation.Uri);
        Assert.Contains("search=Selected", board.Navigation.Uri);
        Assert.Contains("id=\"work-item-detail-panel\"", html);
        Assert.Contains("aria-selected=\"true\"", TreeRow(html, selected.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public async Task Board_ZeroMatchesKeepsFiltersAndTotals(int total)
    {
        var items = Enumerable.Range(0, total).Select(_ => Item(WorkItemStatus.Ready)).ToArray();
        await using var board = new Board(_ => Task.FromResult(Response(items)),
            initialUri: "http://localhost/work-items?search=no-such-item");
        var html = await board.RenderAsync();

        if (total == 0)
            Assert.Contains("No work items yet.", html);
        Assert.DoesNotContain("No work items match the selected filters.", html);
        Assert.Contains("work-item-inspector-empty-icon", html);
        Assert.Contains("Select a plan or work item to inspect it.", html);
        Assert.DoesNotContain("status-accent", html);
        Assert.DoesNotContain("No work items in this status.", html);
        Assert.Contains("Status filter", html);
        Assert.Contains("Kind filter", html);
        Assert.Contains("0 MATCHING", html);
        Assert.Contains($"{total} TOTAL", html);
    }

    [Fact]
    public async Task Toolbar_SearchAndSharedFiltersUpdateMatchesAndUrl()
    {
        var firstPlan = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var secondPlan = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var items = new[]
        {
            Item(WorkItemStatus.Ready, firstPlan, "Needle design ready") with { Kind = WorkItemKind.Design },
            Item(WorkItemStatus.Backlog, firstPlan, "Needle implementation backlog") with { Kind = WorkItemKind.Implementation },
            Item(WorkItemStatus.Done, secondPlan, "Needle design done") with { Kind = WorkItemKind.Design },
            Item(WorkItemStatus.Ready, secondPlan, "Needle design elsewhere") with { Kind = WorkItemKind.Design },
            Item(WorkItemStatus.Ready, firstPlan, "Unrelated design work") with { Kind = WorkItemKind.Design },
            Item(WorkItemStatus.Ready, null, "Needle documentation no plan") with { Kind = WorkItemKind.Documentation },
            Item(WorkItemStatus.Backlog, null, "Needle documentation backlog") with { Kind = WorkItemKind.Documentation }
        };
        await using var board = new Board(
            _ => Task.FromResult(Response(items, items.Length)),
            _ => Task.FromResult(PlansResponse([Plan(firstPlan, "Alpha"), Plan(secondPlan, "Beta")])));

        var html = await board.RenderAsync();
        Assert.Contains("Search work items", html);
        Assert.Contains("Status filter", html);
        Assert.Contains("Kind filter", html);
        Assert.DoesNotContain("Plan filter", html);
        Assert.Contains("6 MATCHING", html);

        html = await board.InvokeAsync("ChangeSearchAsync", "needle");
        Assert.Contains("5 MATCHING", html);
        Assert.Contains("search=needle", board.Navigation.Uri);

        html = await board.InvokeAsync("ChangeStatusFiltersAsync", new[] { WorkItemStatus.Ready, WorkItemStatus.Done });
        Assert.Contains("4 MATCHING", html);
        Assert.Contains("status=ready", board.Navigation.Uri);
        Assert.Contains("status=done", board.Navigation.Uri);

        html = await board.InvokeAsync(
            "ChangeKindFiltersAsync", new[] { WorkItemKind.Design, WorkItemKind.Documentation });
        Assert.Contains("4 MATCHING", html);
        Assert.DoesNotContain("plan=", board.Navigation.Uri);
        Assert.Contains("Alpha", html);
        Assert.Contains("Beta", html);
        Assert.Contains("No plan", html);
        Assert.Contains("Needle design ready", html);
        Assert.Contains("Needle design elsewhere", html);

        html = await board.InvokeAsync("ChangeStatusFiltersAsync", Array.Empty<WorkItemStatus>());
        Assert.DoesNotContain("No work items match the selected filters.", html);
        Assert.Contains("0 MATCHING", html);
        Assert.Contains("7 TOTAL", html);
        Assert.Contains("status=", board.Navigation.Uri);
    }

    [Fact]
    public async Task RemovedBoardViewOpensExplorer()
    {
        await using var page = new Board(
            _ => Task.FromResult(Response([Item(WorkItemStatus.Ready)])),
            initialUri: "http://localhost/work-items?view=board");
        var html = await page.RenderAsync();

        Assert.Contains("PLANS &amp; WORK ITEMS", html);
        Assert.DoesNotContain("Explore · Decompose · Execute", html);
        Assert.DoesNotContain(">Board<", html);
        Assert.Contains("Work Item Explorer", html);
    }

    [Fact]
    public async Task Toolbar_ViewChoicesUpdateSharedUrlState()
    {
        await using var board = new Board(_ => Task.FromResult(Response([Item(WorkItemStatus.Ready)])));
        var html = await board.RenderAsync();

        Assert.Contains("Hierarchy", html);
        Assert.DoesNotContain(">Board<", html);
        Assert.Contains("Flat List", html);
        Assert.Contains("mud-toggle-group", html);
        Assert.Contains("mud-toggle-group-outlined", html);
        Assert.Contains("aria-label=\"Work item view\"", html);
        Assert.Single(Regex.Matches(html, "aria-checked=\"true\"").Cast<Match>());

        html = await board.InvokeAsync("ChangeView", "list");
        Assert.Equal("list", board.State.Context.View);
        Assert.Contains("view=list", board.Navigation.Uri);
        Assert.Single(Regex.Matches(html, "aria-checked=\"true\"").Cast<Match>());

        html = await board.InvokeAsync("ChangeView", "tree");
        Assert.Equal("tree", board.State.Context.View);
        Assert.DoesNotContain("view=", board.Navigation.Uri);
        Assert.Single(Regex.Matches(html, "aria-checked=\"true\"").Cast<Match>());
    }

    [Fact]
    public async Task ViewSwitching_PreservesFiltersAndSelectedItemAcrossAllViews()
    {
        var planId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var selected = Item(WorkItemStatus.Ready, planId, "Selected work");
        await using var board = new Board(
            request => Task.FromResult(PageResponse(request, selected)),
            _ => Task.FromResult(PlansResponse([Plan(planId, "Selected plan")])),
            initialUri: $"http://localhost/work-items?view=list&status=ready&status=blocked&kind=implementation&kind=design&plan={planId:D}&search=Selected&keep=value");
        await board.RenderAsync();
        await board.InvokeActionAsync("ToggleDetails", selected);

        foreach (var view in new[] { "list", "tree" })
        {
            var html = await board.InvokeAsync("ChangeView", view);

            Assert.Equal(view, board.State.Context.View);
            Assert.True(board.State.Context.StatusFilters.SetEquals([WorkItemStatus.Ready, WorkItemStatus.Blocked]));
            Assert.True(board.State.Context.KindFilters.SetEquals([WorkItemKind.Implementation, WorkItemKind.Design]));
            Assert.Equal("Selected", board.State.Context.SearchText);
            Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
            Assert.Equal(selected.Id, board.SelectedItem?.Id);
            Assert.Contains($"item={selected.Id:D}", board.Navigation.Uri);
            Assert.Contains("status=ready", board.Navigation.Uri);
            Assert.Contains("status=blocked", board.Navigation.Uri);
            Assert.Contains("kind=implementation", board.Navigation.Uri);
            Assert.Contains("kind=design", board.Navigation.Uri);
            Assert.DoesNotContain("plan=", board.Navigation.Uri);
            Assert.Contains("search=Selected", board.Navigation.Uri);
            Assert.Contains("keep=value", board.Navigation.Uri);
            Assert.Contains("role=\"complementary\"", html);
        }

        await board.InvokeActionAsync("LoadAsync");
        Assert.True(board.State.Context.StatusFilters.SetEquals([WorkItemStatus.Ready, WorkItemStatus.Blocked]));
        Assert.True(board.State.Context.KindFilters.SetEquals([WorkItemKind.Implementation, WorkItemKind.Design]));
    }

    [Fact]
    public async Task Views_RenderDistinctHierarchyAndFlatListPresentations()
    {
        var parent = Item(WorkItemStatus.Backlog, title: "Parent");
        var child = Item(WorkItemStatus.Ready, title: "Child", parentId: parent.Id);
        var items = new[] { parent, child };

        await using var hierarchy = new Board(
            _ => Task.FromResult(Response(items)),
            initialUri: "http://localhost/work-items?status=ready");
        var html = await hierarchy.RenderAsync();
        Assert.Contains("class=\"work-items-hierarchy work-items-pane-body\"", html);
        Assert.Contains("role=\"treegrid\"", html);
        Assert.Contains("aria-label=\"Work item hierarchy\"", html);
        Assert.Contains("data-depth=\"0\"", html);
        Assert.DoesNotContain("data-depth=\"1\"", html);

        html = await hierarchy.InvokeAsync(
            "HandleTreeKeyAsync", parent.Id, new KeyboardEventArgs { Key = "ArrowRight" });

        Assert.Contains("data-depth=\"1\"", html);
        Assert.Contains("data-context=\"true\"", html);
        Assert.DoesNotContain("work-item-board-column", html);

        await using var list = new Board(
            _ => Task.FromResult(Response(items)),
            initialUri: "http://localhost/work-items?view=list");
        html = await list.RenderAsync();
        Assert.Contains("class=\"work-items-flat-list\"", html);
        Assert.Contains("work-item-list-row", html);
        Assert.DoesNotContain("work-item-plan-heading", html);
        Assert.DoesNotContain("work-item-section-toggle", html);
    }

    [Theory]
    [InlineData("title", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "22222222-2222-4222-8222-222222222222")]
    [InlineData("short-id", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "11111111-1111-4111-8111-111111111111")]
    [InlineData("parent-path", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "22222222-2222-4222-8222-222222222222")]
    [InlineData("kind", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "11111111-1111-4111-8111-111111111111")]
    [InlineData("status", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "11111111-1111-4111-8111-111111111111")]
    [InlineData("plan", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "22222222-2222-4222-8222-222222222222")]
    [InlineData("updated", "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222", "22222222-2222-4222-8222-222222222222")]
    public async Task FlatList_SortsSupportedColumnsAscending(
        string column,
        string firstId,
        string secondId,
        string expectedFirstId)
    {
        var first = Item(
            WorkItemStatus.Backlog,
            Guid.Parse("22222222-2222-4222-8222-222222222222"),
            title: "Zulu child",
            parentId: Guid.Parse("44444444-4444-4444-8444-444444444444")) with
        {
            Id = Guid.Parse(firstId),
            Kind = WorkItemKind.General,
            UpdatedAt = DateTimeOffset.Parse("2025-01-02T00:00:00Z")
        };
        var second = Item(
            WorkItemStatus.Ready,
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            title: "Alpha child",
            parentId: Guid.Parse("33333333-3333-4333-8333-333333333333")) with
        {
            Id = Guid.Parse(secondId),
            Kind = WorkItemKind.Implementation,
            UpdatedAt = DateTimeOffset.Parse("2025-01-01T00:00:00Z")
        };
        var alphaParent = Item(WorkItemStatus.Ready, title: "Alpha parent") with
        {
            Id = Guid.Parse("33333333-3333-4333-8333-333333333333")
        };
        var zuluParent = Item(WorkItemStatus.Ready, title: "Zulu parent") with
        {
            Id = Guid.Parse("44444444-4444-4444-8444-444444444444")
        };
        var alphaPlan = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var zuluPlan = Guid.Parse("22222222-2222-4222-8222-222222222222");
        WorkItemReadModel[] items = [first, second, alphaParent, zuluParent];
        await using var board = new Board(
            _ => Task.FromResult(Response(items)),
            _ => Task.FromResult(PlansResponse([Plan(alphaPlan, "Alpha plan"), Plan(zuluPlan, "Zulu plan")])),
            initialUri: "http://localhost/work-items?view=list");
        var html = await board.RenderAsync();

        if (column == "title")
            await board.InvokeAsync("ToggleListSort", column);
        html = await board.InvokeAsync("ToggleListSort", column);

        var otherId = expectedFirstId == firstId ? secondId : firstId;
        Assert.True(html.IndexOf($"data-work-item-id=\"{expectedFirstId.Replace("-", "")}\"", StringComparison.Ordinal) <
                    html.IndexOf($"data-work-item-id=\"{otherId.Replace("-", "")}\"", StringComparison.Ordinal),
            $"Expected {column} to sort {expectedFirstId} before {otherId}.");

        html = await board.InvokeAsync("ToggleListSort", column);
        Assert.True(html.IndexOf($"data-work-item-id=\"{otherId.Replace("-", "")}\"", StringComparison.Ordinal) <
                    html.IndexOf($"data-work-item-id=\"{expectedFirstId.Replace("-", "")}\"", StringComparison.Ordinal),
            $"Expected descending {column} to sort {otherId} before {expectedFirstId}.");
    }

    [Fact]
    public async Task FlatList_ParentPathNavigatesToTheSelectedAncestor()
    {
        var grandparent = Item(WorkItemStatus.Ready, title: "Grandparent");
        var parent = Item(WorkItemStatus.Ready, title: "Parent", parentId: grandparent.Id);
        var child = Item(WorkItemStatus.Ready, title: "Child", parentId: parent.Id);
        await using var board = new Board(
            _ => Task.FromResult(Response([grandparent, parent, child])),
            initialUri: "http://localhost/work-items?view=list");
        var html = await board.RenderAsync();

        Assert.Contains("work-item-parent-path", html);
        Assert.Contains($"data-parent-path-item-id=\"{parent.Id:N}\"", html);
        Assert.Contains($"data-parent-path-item-id=\"{grandparent.Id:N}\"", html);

        html = await board.InvokeAsync("NavigateDetails", grandparent);

        Assert.Equal(grandparent.Id, board.SelectedItem!.Id);
        Assert.Contains($"item={grandparent.Id:D}", board.Navigation.Uri);
        Assert.Contains("work-item-detail-panel", html);
    }

    [Fact]
    public async Task Toolbar_FilteredTotalsUseUnfilteredApiCountWhenResponseOmitsIt()
    {
        var items = new[]
        {
            Item(WorkItemStatus.Ready, title: "Ready item"),
            Item(WorkItemStatus.Backlog, title: "Backlog item"),
            Item(WorkItemStatus.Done, title: "Done item")
        };
        await using var board = new Board(request =>
        {
            return Task.FromResult(Response(items));
        }, initialUri: "http://localhost/work-items?view=list&status=backlog&status=ready&status=inProgress&status=blocked&status=awaitingReview&status=rejected&status=done&status=cancelled");

        await board.RenderAsync();
        var html = await board.InvokeAsync("ChangeStatusFiltersAsync", new[] { WorkItemStatus.Ready });

        Assert.Contains("1 MATCHING", html);
        Assert.Contains("3 TOTAL", html);
    }

    [Fact]
    public async Task NotificationsAndFiltersUseTheLoadedSnapshot()
    {
        var item = Item(WorkItemStatus.Ready, title: "Before");
        var current = item;
        var listRequests = 0;
        var detailRequests = 0;
        await using var board = new Board(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/work-items")
                listRequests++;
            else if (request.RequestUri.AbsolutePath == $"/api/work-items/{item.Id:D}")
                detailRequests++;
            return Task.FromResult(DetailsResponse(request, [current]));
        });
        await board.RenderAsync();
        current = item with { Title = "After", Version = item.Version + 1 };
        var html = await board.InvokeAsync("OnWorkItemChangesAsync", new[] { item.Id, item.Id }, false);
        Assert.Contains("After", html);
        Assert.Equal(1, listRequests);
        Assert.Equal(1, detailRequests);
        await board.InvokeAsync("ChangeStatusFiltersAsync", new[] { WorkItemStatus.Ready });
        await board.InvokeAsync("ChangeView", "list");
        Assert.Equal(1, listRequests);
    }

    [Fact]
    public async Task Notifications_OutOfOrderResponsesKeepTheNewestItem()
    {
        var item = Item(WorkItemStatus.Ready, title: "Original");
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        await using var board = new Board(request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/work-items/{item.Id:D}")
            {
                if (++reads == 1)
                {
                    firstStarted.SetResult();
                    return firstResponse.Task;
                }
                return Task.FromResult(DetailsResponse(request, [item with { Version = 3, Title = "Newest" }]));
            }
            return Task.FromResult(DetailsResponse(request, [item]));
        });
        await board.RenderAsync();
        var older = board.InvokeAsync("OnWorkItemChangesAsync", new[] { item.Id }, false);
        await firstStarted.Task;
        var html = await board.InvokeAsync("OnWorkItemChangesAsync", new[] { item.Id }, false);
        Assert.Contains("Newest", html);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost/api/work-items/{item.Id:D}");
        firstResponse.SetResult(DetailsResponse(request, [item with { Version = 2, Title = "Older" }]));
        html = await older;
        Assert.Contains("Newest", html);
        Assert.DoesNotContain("Older", html);
    }

    [Fact]
    public async Task NotificationBatch_ContinuesAfterOneItemFails()
    {
        var first = Item(WorkItemStatus.Ready, title: "First");
        var second = Item(WorkItemStatus.Ready, title: "Second");
        var fail = false;
        var secondReads = 0;
        await using var board = new Board(request =>
        {
            if (fail && request.RequestUri!.AbsolutePath == $"/api/work-items/{first.Id:D}")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            if (fail && request.RequestUri!.AbsolutePath == $"/api/work-items/{second.Id:D}")
            {
                secondReads++;
                return Task.FromResult(DetailsResponse(request, [second with { Version = 2, Title = "Updated second" }]));
            }
            return Task.FromResult(DetailsResponse(request, [first, second]));
        });
        await board.RenderAsync();
        fail = true;
        var html = await board.InvokeAsync("OnWorkItemChangesAsync", new[] { first.Id, second.Id }, false);
        Assert.Equal(1, secondReads);
        Assert.Contains("Updated second", html);
        Assert.Contains("Reload work items", html);
    }

    [Fact]
    public async Task LifecycleNotificationDuringRefreshLoadsTheLatestVersion()
    {
        var item = Item(WorkItemStatus.Ready, title: "Original");
        var current = item;
        var hold = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { id = item.Id }) });
            if (hold && request.RequestUri!.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal))
            {
                hold = false;
                started.SetResult();
                return release.Task;
            }
            return Task.FromResult(DetailsResponse(request, [current]));
        });
        await board.RenderAsync();
        await board.InvokeAsync("ToggleDetails", item);
        await board.SetLifecycleFieldAsync("_reason", "Pending draft");
        current = item with { Version = 2, Title = "Earlier" };
        hold = true;
        var reload = board.InvokeLifecycleAsync("MarkReadyAsync");
        await started.Task;
        current = item with { Version = 3, Title = "Newest" };
        await board.InvokeLifecycleAsync("RefreshFromNotificationAsync");
        release.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = JsonContent.Create(new { items = Array.Empty<object>() }) });
        var html = await reload;
        Assert.Contains("Newest", html);
        Assert.DoesNotContain("Earlier", html);
    }

    [Fact]
    public async Task Toolbar_CreateWorkItemPostsAndRefreshesTheCurrentView()
    {
        var existing = Item(WorkItemStatus.Ready, title: "Existing item");
        var created = Item(WorkItemStatus.Backlog, title: "Created item");
        var createdId = Guid.Empty;
        var createRequests = 0;
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                createRequests++;
                createdId = created.Id;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(new { id = createdId })
                });
            }

            return Task.FromResult(DetailsResponse(request, createRequests == 0 ? [existing] : [existing, created]));
        });

        var html = await board.RenderAsync();
        Assert.Contains("New work item", html);

        html = await board.InvokeAsync("OpenCreateDialog");
        await board.InvokeAfterRenderAsync();
        Assert.Contains("role=\"dialog\"", html);
        Assert.Contains("aria-label=\"Create work item\"", html);
        Assert.Contains("Title", html);
        Assert.Contains("Description", html);
        Assert.Contains("Kind", html);

        board.SetPageField("_newTitle", "Created item");
        board.SetPageField("_newDescription", "Created from the toolbar.");
        board.SetPageField("_newKind", WorkItemKind.Design);
        html = await board.InvokeAsync("CreateWorkItemAsync");

        Assert.Equal(1, createRequests);
        Assert.Equal(created.Id, createdId);
        Assert.Contains("Created item", html);
        Assert.Contains("Existing item", html);
        Assert.DoesNotContain("aria-label=\"Create work item\"", html);
    }

    [Fact]
    public async Task Toolbar_CreateWorkItemClearsFiltersThatWouldHideTheNewItem()
    {
        var existing = Item(WorkItemStatus.Done, title: "Existing item");
        var created = Item(WorkItemStatus.Backlog, title: "Created item");
        var createRequests = 0;
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                createRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(new { id = created.Id })
                });
            }

            return Task.FromResult(DetailsResponse(request, createRequests == 0 ? [existing] : [existing, created]));
        }, initialUri: $"http://localhost/work-items?view=list&status=done&kind=bug&plan={Guid.NewGuid():D}&search=existing");

        await board.RenderAsync();
        board.SetPageField("_newTitle", "Created item");
        var html = await board.InvokeAsync("CreateWorkItemAsync");

        Assert.Equal(1, createRequests);
        Assert.Contains("Created item", html);
        Assert.True(board.State.Context.StatusFilters.SetEquals(WorkItemViewContext.Default.StatusFilters));
        Assert.True(board.State.Context.KindFilters.SetEquals(WorkItemViewContext.Default.KindFilters));
        Assert.Equal("", board.State.Context.SearchText);
        Assert.DoesNotContain("status=", board.Navigation.Uri);
        Assert.DoesNotContain("kind=", board.Navigation.Uri);
        Assert.DoesNotContain("plan=", board.Navigation.Uri);
        Assert.DoesNotContain("search=", board.Navigation.Uri);
    }

    [Fact]
    public async Task CreatedItem_WhenDetailsFail_ClosesFormAndOffersRecovery()
    {
        var created = Item(WorkItemStatus.Backlog, title: "Created");
        var posts = 0;
        var fail = true;
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
                { Content = JsonContent.Create(new { id = created.Id }) });
            }
            if (fail && request.RequestUri!.AbsolutePath == $"/api/work-items/{created.Id:D}")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            return Task.FromResult(DetailsResponse(request, posts == 0 ? [] : [created]));
        });
        await board.RenderAsync();
        await board.InvokeAsync("OpenCreateDialog");
        board.SetPageField("_newTitle", "Created");
        var html = await board.InvokeAsync("CreateWorkItemAsync");
        Assert.DoesNotContain("aria-label=\"Create work item\"", html);
        Assert.Contains("was created", html);
        Assert.Contains("Reload work items", html);
        Assert.Equal(1, posts);
        fail = false;
        html = await board.InvokeAsync("RecoverUpdatesAsync");
        Assert.Contains("Created", html);
        Assert.Equal(1, posts);
    }

    [Fact]
    public async Task NotificationFailure_ShowsRecoveryInsteadOfSuccessNotice()
    {
        var item = Item(WorkItemStatus.Ready);
        var fail = false;
        await using var board = new Board(request =>
            Task.FromResult(fail && request.RequestUri!.AbsolutePath == $"/api/work-items/{item.Id:D}"
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : DetailsResponse(request, [item])));
        await board.RenderAsync();
        await board.InvokeAsync("ToggleDetails", item);
        fail = true;
        var html = await board.InvokeAsync("OnWorkItemChangesAsync", new[] { item.Id }, false);
        Assert.Contains("could not be loaded", html);
        Assert.Contains("Reload work items", html);
        Assert.DoesNotContain("changed elsewhere", html);
        fail = false;
        html = await board.InvokeAsync("RecoverUpdatesAsync");
        Assert.DoesNotContain("could not be loaded", html);
    }

    [Fact]
    public async Task FullRefreshFailure_ShowsErrorUntilRecovery()
    {
        var item = Item(WorkItemStatus.Ready);
        var fail = false;
        await using var board = new Board(request => Task.FromResult(
            fail && request.RequestUri!.AbsolutePath == "/api/work-items"
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                { Content = JsonContent.Create(new { title = "Read failed", code = "read_failed" }) }
                : DetailsResponse(request, [item])));
        await board.RenderAsync();
        await board.InvokeAsync("ToggleDetails", item);
        fail = true;
        var html = await board.InvokeAsync("OnWorkItemChangesAsync", new[] { item.Id }, true);
        Assert.Contains("Read failed [read_failed].", html);
        Assert.Contains("Retry", html);
        fail = false;
        html = await board.InvokeAsync("LoadAsync");
        Assert.DoesNotContain("Read failed [read_failed].", html);
        Assert.DoesNotContain("Retry", html);
        Assert.Equal(item.Id, board.SelectedItem?.Id);
    }

    [Fact]
    public async Task Toolbar_CreateWorkItemShowsApiFailureAndKeepsTheDialogOpen()
    {
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = JsonContent.Create(new
                    {
                        title = "The title is invalid.",
                        code = "validation_failed",
                        detail = "The title is required.",
                        traceId = "test-trace"
                    })
                });
            return Task.FromResult(Response([]));
        });
        await board.RenderAsync();
        await board.InvokeAsync("OpenCreateDialog");
        board.SetPageField("_newTitle", "Invalid title");

        var html = await board.InvokeAsync("CreateWorkItemAsync");

        Assert.Contains("The title is invalid.", html);
        Assert.Contains("validation_failed", html);
        Assert.Contains("The title is required.", html);
        Assert.Contains("test-trace", html);
        Assert.Contains("aria-label=\"Create work item\"", html);
    }

    [Fact]
    public async Task Toolbar_SearchWithNoMatchesShowsFilteredEmptyState()
    {
        await using var board = new Board(
            _ => Task.FromResult(Response([Item(WorkItemStatus.Ready), Item(WorkItemStatus.Backlog)])));
        await board.RenderAsync();

        var html = await board.InvokeAsync("ChangeSearchAsync", "missing");

        Assert.DoesNotContain("No work items match the selected filters.", html);
        Assert.Contains("work-item-inspector-empty-icon", html);
        Assert.Contains("0 MATCHING", html);
        Assert.Contains("2 TOTAL", html);
    }

    [Fact]
    public async Task Board_LoadingAndFailureDoNotShowEmptyStateAndRetryRestoresItems()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var board = new Board(_ => pending.Task);
        var loading = await board.BeginAsync();
        Assert.Contains("Loading work items.", loading);
        Assert.DoesNotContain("No work items match", loading);
        pending.SetResult(new(HttpStatusCode.InternalServerError)
        {
            Content = JsonContent.Create(new { title = "Read failed", code = "read_failed" })
        });
        var failed = await board.CompleteAsync();
        Assert.Contains("Read failed", failed);
        Assert.Contains("Retry", failed);
        Assert.DoesNotContain("No work items match", failed);
        board.Send = _ => Task.FromResult(Response([Item(WorkItemStatus.Ready)]));
        var restored = await board.InvokeAsync("LoadAsync");
        Assert.Contains("data-status=\"ready\"", restored);
        Assert.DoesNotContain("Read failed", restored);
    }

    [Fact]
    public async Task Page_UpdatesSharedUrlContextAndRetainsSelectedItemAcrossFilterAndRefresh()
    {
        var selected = Item(WorkItemStatus.Backlog, title: "Selected work");
        var replacement = Item(WorkItemStatus.Done, title: "Other work");
        await using var board = new Board(request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/work-items/{selected.Id:D}")
                return Task.FromResult(WorkItemResponse(selected));
            if (request.RequestUri.AbsolutePath == $"/api/work-items/{replacement.Id:D}")
                return Task.FromResult(WorkItemResponse(replacement));
            if (request.RequestUri.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal) ||
                request.RequestUri.AbsolutePath.EndsWith("/reviews", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { items = Array.Empty<object>() })
                });

            return Task.FromResult(Response([selected, replacement], 2));
        }, initialUri: "http://localhost/work-items?keep=retained&view=list&search=term");
        await board.RenderAsync();

        Assert.Equal("list", board.State.Context.View);
        Assert.Equal("term", board.State.Context.SearchText);

        await board.InvokeActionAsync("ToggleDetails", selected);
        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);
        Assert.Contains("keep=retained", board.Navigation.Uri);
        Assert.Contains($"item={selected.Id:D}", board.Navigation.Uri);

        await board.InvokeActionAsync("ChangeStatusFiltersAsync", new[] { WorkItemStatus.Done });
        Assert.True(board.State.Context.StatusFilters.SetEquals([WorkItemStatus.Done]));
        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);
        Assert.Contains("status=done", board.Navigation.Uri);

        await board.InvokeActionAsync("LoadAsync");
        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);

        await board.InvokeActionAsync("ToggleDetails", replacement);
        Assert.Equal(replacement.Id, board.State.Context.SelectedItemId);

        await board.InvokeActionAsync("CloseDetails");
        Assert.Null(board.State.Context.SelectedItemId);
        Assert.DoesNotContain("item=", board.Navigation.Uri);
    }

    [Fact]
    public async Task DetailsPanel_OpensWithoutChangingViewFiltersOrSearch()
    {
        var item = Item(WorkItemStatus.Backlog, title: "Selected work");
        await using var board = new Board(
            request => Task.FromResult(PageResponse(request, item)),
            initialUri: "http://localhost/work-items?view=list&status=backlog&kind=implementation&search=keep&keep=value");
        await board.RenderAsync();

        var html = await board.InvokeAsync("ToggleDetails", item);

        Assert.Contains("role=\"complementary\"", html);
        Assert.DoesNotContain("aria-modal=\"true\"", html);
        Assert.Equal("list", board.State.Context.View);
        Assert.True(board.State.Context.StatusFilters.SetEquals([WorkItemStatus.Backlog]));
        Assert.True(board.State.Context.KindFilters.SetEquals([WorkItemKind.Implementation]));
        Assert.Equal("keep", board.State.Context.SearchText);
        Assert.Equal(item.Id, board.State.Context.SelectedItemId);
        Assert.Contains("view=list", board.Navigation.Uri);
        Assert.Contains("status=backlog", board.Navigation.Uri);
        Assert.Contains("kind=implementation", board.Navigation.Uri);
        Assert.Contains("search=keep", board.Navigation.Uri);
        Assert.Contains("keep=value", board.Navigation.Uri);
        Assert.Contains("Mark ready", html);
    }

    [Fact]
    public async Task DetailsPanel_ShowsSupportedFieldsAcrossDetailsChildrenAndActivityTabs()
    {
        var planId = Guid.NewGuid();
        var parent = Item(WorkItemStatus.Ready, planId, "Parent item");
        var dependency = Item(WorkItemStatus.Done, planId, "Dependency item");
        var selected = Item(WorkItemStatus.Ready, planId, "Selected item", parent.Id) with
        {
            Description = "Supported item description",
            Dependencies = [dependency.Id],
            Version = 7,
            AttemptCount = 2,
            VerificationCriteria =
            [
                new(Guid.NewGuid(), "Verify the selected item", VerificationMethod.Automated, "Run the focused test.")
            ]
        };
        var authoritativeItem = selected with
        {
            Title = "Current detail title",
            Description = "Current detail description",
            Version = 8
        };
        var dependent = Item(WorkItemStatus.Backlog, planId, "Dependent item") with
        {
            Dependencies = [selected.Id]
        };
        var completedChild = Item(WorkItemStatus.Done, planId, "Completed child", selected.Id);
        var cancelledChild = Item(WorkItemStatus.Cancelled, planId, "Cancelled child", selected.Id);
        var grandchild = Item(WorkItemStatus.Ready, planId, "Grandchild", completedChild.Id);
        var items = new[]
        {
            parent, dependency, selected, dependent, completedChild, cancelledChild, grandchild
        };
        await using var board = new Board(
            request => Task.FromResult(request.RequestUri!.AbsolutePath == $"/api/work-items/{selected.Id:D}"
                ? WorkItemResponse(authoritativeItem)
                : DetailsResponse(request, items)),
            _ => Task.FromResult(PlansResponse([Plan(planId, "Supported plan")])),
            initialUri: "http://localhost/work-items?view=list");
        await board.RenderAsync();

        var html = await board.InvokeAsync("ToggleDetails", selected);

        Assert.Contains("role=\"tablist\"", html);
        Assert.Contains("aria-selected=\"true\"", TabButton(html, "work-item-tab-details"));
        Assert.Contains(">Details</button>", html);
        Assert.Contains(">Children</button>", html);
        Assert.Contains(">Activity</button>", html);
        foreach (var value in new[]
        {
            selected.Id.ToString(), "Current detail title", "Current detail description", "Implementation", "Ready",
            "Supported plan", "Parent item", "Dependency item", "Dependent item", "Verify the selected item",
            "Run the focused test.", "Version", "8", "Attempts", "2"
        })
            Assert.Contains(value, html);
        Assert.Contains("role=\"tabpanel\"", html);

        html = await board.SelectPanelTabAsync("children");

        Assert.Contains("aria-selected=\"false\"", TabButton(html, "work-item-tab-details"));
        Assert.Contains("aria-selected=\"true\"", TabButton(html, "work-item-tab-children"));
        Assert.Contains("aria-label=\"Children\"", html);
        Assert.Contains("Completed child", html);
        Assert.Contains("Cancelled child", html);
        Assert.Contains("Direct children: 1 of 1 done", html);
        Assert.Contains("All descendants: 1 of 2 done", html);

        html = await board.SelectPanelTabAsync("activity");

        Assert.Contains("aria-selected=\"false\"", TabButton(html, "work-item-tab-children"));
        Assert.Contains("aria-selected=\"true\"", TabButton(html, "work-item-tab-activity"));
        Assert.Contains("aria-label=\"Activity\"", html);
        Assert.Contains("LIFECYCLE", html);
        Assert.Contains("EXECUTION HISTORY", html);
        Assert.Contains("REVIEW HISTORY", html);

        html = await board.SetLifecycleFieldAsync("_reason", "Retained lifecycle draft");
        html = await board.SelectPanelTabAsync("children");
        html = await board.SelectPanelTabAsync("activity");

        Assert.Contains("Retained lifecycle draft", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChildCreation_KeepsDraftLockedUntilPageRefreshSucceeds(bool filtered)
    {
        var parent = Item(WorkItemStatus.Backlog, title: "Parent");
        var child = Item(WorkItemStatus.Backlog, title: "New child", parentId: parent.Id);
        var created = false;
        var failList = false;
        var posts = 0;
        await using var board = new Board(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                created = true;
                failList = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { ids = new[] { child.Id } })
                });
            }
            if (failList && (request.RequestUri!.AbsolutePath == $"/api/work-items/{child.Id:D}"
                || request.RequestUri.AbsolutePath == "/api/work-items"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = JsonContent.Create(new { code = "list_failed", title = "List failed" })
                });
            return Task.FromResult(DetailsResponse(request, created ? [parent, child] : [parent]));
        }, initialUri: filtered
            ? "http://localhost/work-items?view=list&status=backlog"
            : "http://localhost/work-items?view=list");
        await board.RenderAsync();
        await board.InvokeAsync("ToggleDetails", parent);
        await board.SelectPanelTabAsync("children");

        var html = await board.CreateChildAsync("New child");

        Assert.Contains("authoritative refresh failed", html);
        Assert.Contains("New child", html);
        Assert.Contains("Reload current state", html);
        Assert.DoesNotContain("Child created. Current item and children are refreshed.", html);
        Assert.True(board.ChildRefreshRequired);
        await board.CreateChildAsync("New child");
        Assert.Equal(1, posts);
        html = await board.ReloadChildAsync();
        Assert.True(board.ChildRefreshRequired);
        Assert.Contains("Current state could not be loaded", html);
        Assert.Contains("New child", html);

        failList = false;
        html = await board.ReloadChildAsync();

        Assert.False(board.ChildRefreshRequired);
        Assert.Contains("New child", html);
        Assert.Contains("Direct children: 0 of 1 done", html);
        Assert.Contains("Check them before another attempt", html);
        Assert.Equal(1, posts);
    }

    [Fact]
    public async Task DetailsPanel_TabKeysMoveSelectionFocusAndTheSingleTabStop()
    {
        var item = Item(WorkItemStatus.Ready);
        var storage = new FakeSessionStorage();
        await using var board = new Board(
            request => Task.FromResult(PageResponse(request, item)), sessionStorage: storage,
            initialUri: "http://localhost/work-items?view=list");
        await board.RenderAsync();
        var html = await board.InvokeAsync("ToggleDetails", item);
        await board.InvokePanelAfterRenderAsync();

        Assert.Contains("tabindex=\"0\"", TabButton(html, "work-item-tab-details"));
        Assert.Contains("tabindex=\"-1\"", TabButton(html, "work-item-tab-children"));
        Assert.Contains("tabindex=\"-1\"", TabButton(html, "work-item-tab-activity"));

        foreach (var (key, expected) in new[]
        {
            ("ArrowRight", "children"), ("ArrowRight", "activity"), ("ArrowRight", "details"),
            ("ArrowLeft", "activity"), ("Home", "details"), ("End", "activity")
        })
        {
            html = await board.InvokePanelTabKeyAsync(key);
            await board.InvokePanelAfterRenderAsync();
            Assert.Equal($"work-item-tab-{expected}", storage.FocusedTabId);
            foreach (var tab in new[] { "details", "children", "activity" })
            {
                var button = TabButton(html, $"work-item-tab-{tab}");
                Assert.Contains($"tabindex=\"{(tab == expected ? 0 : -1)}\"", button);
                Assert.Contains($"aria-selected=\"{(tab == expected ? "true" : "false")}\"", button);
            }
        }
        html = await board.InvokePanelTabKeyAsync("Tab");
        Assert.Contains("aria-selected=\"true\"", TabButton(html, "work-item-tab-activity"));
    }

    [Fact]
    public async Task DetailsPanel_NavigatesEveryRelationshipAndPreservesViewFiltersAndExpansion()
    {
        var planId = Guid.NewGuid();
        var ancestor = Item(WorkItemStatus.Ready, planId, "Ancestor") with { Description = "preserve navigation context" };
        var parent = Item(WorkItemStatus.Ready, planId, "Parent", ancestor.Id) with { Description = "preserve navigation context" };
        var dependency = Item(WorkItemStatus.Ready, planId, "Dependency") with { Description = "preserve navigation context" };
        var selected = Item(WorkItemStatus.Ready, planId, "Selected", parent.Id) with
        {
            Dependencies = [dependency.Id],
            Description = "preserve navigation context"
        };
        var child = Item(WorkItemStatus.Ready, planId, "Child", selected.Id) with { Description = "preserve navigation context" };
        var reverseDependent = Item(WorkItemStatus.Ready, planId, "Reverse dependent") with
        {
            Dependencies = [selected.Id],
            Description = "preserve navigation context"
        };
        var expandedItem = Item(WorkItemStatus.Ready, planId, "Previously expanded") with
        {
            Description = "preserve navigation context"
        };
        var items = new[] { ancestor, parent, dependency, selected, child, reverseDependent, expandedItem };
        await using var board = new Board(
            request => Task.FromResult(DetailsResponse(request, items)),
            _ => Task.FromResult(PlansResponse([Plan(planId, "Navigation plan")])),
            initialUri: $"http://localhost/work-items?view=list&status=ready&kind=implementation&plan={planId:D}&search=preserve&keep=value");
        board.State.SetExpanded(expandedItem.Id, true);
        await board.RenderAsync();
        var html = await board.InvokeAsync("ToggleDetails", selected);

        Assert.Contains("aria-label=\"Work item ancestors\"", html);
        Assert.Contains(ancestor.Title, html);
        Assert.Contains(parent.Title, html);
        Assert.Contains("REQUIRED BY", html);
        Assert.Contains(reverseDependent.Title, html);

        var activeTab = "details";
        foreach (var (target, tab, navigate) in new (WorkItemReadModel, string, Func<Task<string>>)[]
        {
            (parent, "details", () => board.NavigateDetailsLinkAsync(parent)),
            (ancestor, "details", () => board.NavigatePanelAsync(ancestor.Id)),
            (child, "children", () => board.NavigatePanelLinkAsync(child)),
            (dependency, "details", () => board.NavigateDetailsLinkAsync(dependency)),
            (reverseDependent, "details", () => board.NavigateDetailsLinkAsync(reverseDependent))
        })
        {
            if (activeTab != tab)
            {
                html = await board.SelectPanelTabAsync(tab);
                activeTab = tab;
                if (tab == "children")
                {
                    Assert.Contains("DIRECT CHILDREN", html);
                    Assert.Contains(child.Title, html);
                }
            }

            html = await navigate();

            Assert.Equal(target.Id, board.State.Context.SelectedItemId);
            Assert.Equal(target.Id, board.SelectedItem?.Id);
            Assert.Equal("list", board.State.Context.View);
            Assert.True(board.State.Context.StatusFilters.SetEquals([WorkItemStatus.Ready]));
            Assert.True(board.State.Context.KindFilters.SetEquals([WorkItemKind.Implementation]));
            Assert.Equal("preserve", board.State.Context.SearchText);
            Assert.Contains("role=\"complementary\"", html);
            Assert.Contains(target.Title, html);
            Assert.Contains("view=list", board.Navigation.Uri);
            Assert.Contains("status=ready", board.Navigation.Uri);
            Assert.Contains("kind=implementation", board.Navigation.Uri);
            Assert.DoesNotContain("plan=", board.Navigation.Uri);
            Assert.Contains("search=preserve", board.Navigation.Uri);
            Assert.Contains("keep=value", board.Navigation.Uri);
            Assert.Contains(expandedItem.Id, board.State.ExpandedNodeIds);
            Assert.Contains("aria-selected=\"true\"", TabButton(html, $"work-item-tab-{activeTab}"));
        }

        Assert.Contains(ancestor.Id, board.State.ExpandedNodeIds);
        Assert.Contains(parent.Id, board.State.ExpandedNodeIds);
        Assert.Contains(selected.Id, board.State.ExpandedNodeIds);
    }

    [Theory]
        [InlineData("list")]
    public async Task DetailsPanel_FilteredDecompositionRefreshesChildrenAndKeepsNavigationOpen(string view)
    {
        var executionId = Guid.NewGuid();
        var parent = Item(WorkItemStatus.AwaitingReview, title: "Recovery parent") with
        {
            CurrentExecutionId = executionId
        };
        var child = Item(WorkItemStatus.Backlog, title: "New recovery child", parentId: parent.Id) with
        {
            Kind = WorkItemKind.General
        };
        var decomposed = false;
        await using var board = new Board(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/review/decompose", StringComparison.Ordinal))
            {
                decomposed = true;
                parent = parent with { Status = WorkItemStatus.Ready, CurrentExecutionId = null, Dependencies = [child.Id] };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { id = executionId })
                });
            }
            if (path.EndsWith("/executions", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { items = new[]
                    {
                        new WorkExecutionReadModel(executionId, parent.Id, Guid.NewGuid(),
                            Cylon.Application.Contracts.WorkActors.WorkActorKind.Human, 1, null, null, 1,
                            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, WorkExecutionOutcome.Failed, "Needs recovery",
                            new(Cylon.Application.Contracts.AttributionKind.Human, null,
                                Cylon.Application.Contracts.AttributionSource.Caller))
                    } }, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    {
                        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                    })
                });
            var items = decomposed ? new[] { parent, child } : [parent];
            if (path == "/api/work-items")
            {
                var filtered = request.RequestUri.Query.Contains("status=", StringComparison.Ordinal)
                    || request.RequestUri.Query.Contains("kind=", StringComparison.Ordinal);
                return Task.FromResult(Response(filtered
                    ? items.Where(item => item.Status == WorkItemStatus.AwaitingReview
                        && item.Kind == WorkItemKind.Implementation).ToArray()
                    : items, items.Length));
            }
            return Task.FromResult(DetailsResponse(request, items));
        }, initialUri: $"http://localhost/work-items?view={view}&status=awaitingReview&kind=implementation&keep=value");
        await board.RenderAsync();
        await board.InvokeAsync("ToggleDetails", parent);

        var html = await board.DecomposePanelAsync(child);

        Assert.True(decomposed, html);
        Assert.Contains("New recovery child", html);
        Assert.Contains("role=\"complementary\"", html);
        Assert.Equal(parent.Id, board.SelectedItem?.Id);
        Assert.Contains("status=awaitingReview", board.Navigation.Uri, StringComparison.OrdinalIgnoreCase);
        Assert.True(board.State.Context.KindFilters.SetEquals([WorkItemKind.Implementation]));

        html = await board.NavigatePanelAsync(child.Id);

        Assert.Equal(child.Id, board.SelectedItem?.Id);
        Assert.Equal(view, board.State.Context.View);
        Assert.Contains("keep=value", board.Navigation.Uri);
        Assert.Contains("role=\"complementary\"", html);
        Assert.Contains(child.Description, html);
    }

    [Fact]
    public async Task Hierarchy_RestoresSavedExpansionWhenPageReloads()
    {
        var root = Item(WorkItemStatus.Ready, title: "Saved root");
        var child = Item(WorkItemStatus.Ready, title: "Saved child", parentId: root.Id);
        var storage = new FakeSessionStorage();
        await using (var board = new Board(
            _ => Task.FromResult(Response([root, child])), sessionStorage: storage))
        {
            await board.RenderAsync();
            await board.InvokeAfterRenderAsync();
            await board.InvokeAsync("ToggleTreeItem", root.Id, false);
            await board.WaitForStorageAsync();
            Assert.NotNull(storage.Value);
        }

        await using var restored = new Board(
            _ => Task.FromResult(Response([root, child])), sessionStorage: storage);
        await restored.RenderAsync();
        await restored.InvokeAfterRenderAsync();
        var html = await restored.CurrentHtmlAsync();

        Assert.Contains("aria-expanded=\"true\"", TreeRow(html, root.Id));
        Assert.Contains(child.Title, html);
    }

    [Fact]
    public async Task Page_ShowsNoticeWhenSessionStorageCannotBeReadOrWritten()
    {
        var item = Item(WorkItemStatus.Done);
        var sessionStorage = new FakeSessionStorage { FailReads = true, FailWrites = true };
        await using var board = new Board(
            request => Task.FromResult(PageResponse(request, item)),
            sessionStorage: sessionStorage);

        await board.RenderAsync();
        await board.InvokeAfterRenderAsync();
        var html = await board.CurrentHtmlAsync();

        Assert.Contains("Expansion state could not be loaded from browser session storage", html);

        await board.InvokeActionAsync("ToggleDetails", item);
        Assert.Contains($"item={item.Id:D}", board.Navigation.Uri);

        await board.InvokeActionAsync("ToggleHierarchyGroup", (Guid?)null);
        await board.WaitForStorageAsync();
        html = await board.CurrentHtmlAsync();

        Assert.Contains("Expansion state could not be saved to browser session storage", html);
        Assert.Null(sessionStorage.Value);
    }

    private static void AssertSectionExpanded(string html, WorkItemStatus status, bool expanded)
        => AssertSectionExpanded(html, SectionId(null, status), expanded);

    private static void AssertHierarchyGroupExpanded(string html, Guid planId, bool expanded)
    {
        var control = Regex.Match(html, $"<button[^>]*aria-controls=\"work-item-tree-content-{planId:N}\"[^>]*>").Value;
        Assert.NotEmpty(control);
        Assert.Contains($"aria-expanded=\"{expanded.ToString().ToLowerInvariant()}\"", control);
    }

    private static void AssertSectionExpanded(string html, string sectionId, bool expanded)
    {
        var control = Regex.Match(html, $"<button[^>]*aria-controls=\"{sectionId}\"[^>]*>").Value;
        Assert.NotEmpty(control);
        Assert.Contains($"aria-expanded=\"{expanded.ToString().ToLowerInvariant()}\"", control);
    }

    private static string TreeRow(string html, Guid itemId)
    {
        var marker = html.IndexOf($"id=\"work-item-tree-row-{itemId:N}\"", StringComparison.Ordinal);
        Assert.True(marker >= 0, $"No tree row found for {itemId:D}.");
        var start = html.LastIndexOf("<tr", marker, StringComparison.Ordinal);
        var end = html.IndexOf("</tr>", marker, StringComparison.Ordinal);
        Assert.True(start >= 0 && end >= start, $"The tree row for {itemId:D} is incomplete.");
        return html[start..(end + "</tr>".Length)];
    }

    private static string TreeConnectors(string html, Guid itemId)
    {
        var row = TreeRow(html, itemId);
        var match = Regex.Match(row, "<span class=\"work-item-tree-indent\" aria-hidden=\"true\">(.*?)</span>",
            RegexOptions.Singleline);
        Assert.True(match.Success, "The decorative tree connector is missing.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string Inspector(string html)
    {
        var start = html.IndexOf("work-items-pane work-item-inspector-pane", StringComparison.Ordinal);
        Assert.True(start >= 0, "The inspector pane is missing.");
        return System.Net.WebUtility.HtmlDecode(html[start..]);
    }

    private static string Breadcrumb(string inspector) =>
        Regex.Match(inspector, "<nav[^>]*aria-label=\"Work item ancestors\".*?</nav>", RegexOptions.Singleline).Value;

    private static string Marked(string inspector, string attribute)
    {
        var start = inspector.IndexOf(attribute, StringComparison.Ordinal);
        Assert.True(start >= 0, $"No inspector element marked {attribute}.");
        var next = inspector.IndexOf("data-inspector-", start + attribute.Length, StringComparison.Ordinal);
        return inspector[start..(next < 0 ? inspector.Length : next)];
    }

    private static string InspectorRow(string inspector, string attribute, Guid itemId)
    {
        var match = Regex.Match(inspector, $"<button[^>]*{attribute}=\"{itemId:N}\"[^>]*>.*?</button>", RegexOptions.Singleline);
        Assert.True(match.Success, $"No inspector row found for {itemId:D}.");
        return match.Value;
    }

    private static string DependencyList(string inspector, string name)
    {
        var marker = inspector.IndexOf($"data-dependency-list=\"{name}\"", StringComparison.Ordinal);
        Assert.True(marker >= 0, $"No dependency list found for {name}.");
        var next = inspector.IndexOf("data-dependency-list=", marker + "data-dependency-list=".Length,
            StringComparison.Ordinal);
        return inspector[marker..(next < 0 ? inspector.Length : next)];
    }

    private static string TreeExpander(string html, Guid itemId)
    {
        var row = TreeRow(html, itemId);
        var match = Regex.Match(row, "<button[^>]*class=\"work-item-tree-expander\"[^>]*>.*?</button>", RegexOptions.Singleline);
        Assert.True(match.Success, $"No tree expander found for {itemId:D}.");
        return System.Net.WebUtility.HtmlDecode(match.Value);
    }

    private static string SectionId(Guid? planId, WorkItemStatus status) =>
        $"work-items-{planId?.ToString("N") ?? "unplanned"}-{status}";

    private static string TabButton(string html, string tabId)
    {
        var match = Regex.Match(html,
            $"<button(?=[^>]*role=\"tab\")(?=[^>]*id=\"{Regex.Escape(tabId)}\")[^>]*>.*?</button>",
            RegexOptions.Singleline);
        Assert.True(match.Success, $"The tab button '{tabId}' was not rendered.");
        return match.Value;
    }

    private static WorkItemReadModel Item(
        WorkItemStatus status,
        Guid? planId = null,
        string? title = null,
        Guid? parentId = null) =>
        new(Guid.NewGuid(), parentId, title ?? $"{status} work", "Description", 1, status, WorkItemKind.Implementation,
            [], [], DateTimeOffset.UtcNow, null, null, 0, planId);

    private static PlanReadModel Plan(Guid id, string title) =>
        new(id, title, "", [], PlanStatus.Draft, 1, 1, null, null, null, DateTimeOffset.UtcNow, null);

    private static HttpResponseMessage Response(WorkItemReadModel[] items, int? unfilteredTotal = null) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new ApiPage<WorkItemReadModel>(1, 100, items.Length, 1, items, unfilteredTotal),
                options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                })
        };

    private static HttpResponseMessage PlansResponse(PlanReadModel[] items) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(
                new ApiPage<PlanReadModel>(1, 100, items.Length, 1, items),
                options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                })
        };

    private static HttpResponseMessage PlanDetailResponse(PlanReadModel plan)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
                Content = JsonContent.Create(plan, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                })
        };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"1\"");
        return response;
    }

    private static HttpResponseMessage WorkItemResponse(WorkItemReadModel item)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(item, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
            })
        };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"1\"");
        return response;
    }

    private static HttpResponseMessage PageResponse(HttpRequestMessage request, WorkItemReadModel item)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == $"/api/work-items/{item.Id:D}")
            return WorkItemResponse(item);
        if (path.EndsWith("/executions", StringComparison.Ordinal) ||
            path.EndsWith("/reviews", StringComparison.Ordinal))
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { items = Array.Empty<object>() })
            };
        return Response([item]);
    }

    private static HttpResponseMessage DetailsResponse(
        HttpRequestMessage request,
        WorkItemReadModel[] items)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/api/work-items/", StringComparison.Ordinal) &&
            Guid.TryParse(path["/api/work-items/".Length..], out var itemId) &&
            items.FirstOrDefault(item => item.Id == itemId) is { } item)
            return WorkItemResponse(item);
        if (path.EndsWith("/executions", StringComparison.Ordinal) ||
            path.EndsWith("/reviews", StringComparison.Ordinal))
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { items = Array.Empty<object>() })
            };
        return Response(items, items.Length);
    }

    private sealed class Board : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly Activator _activator = new();
        private HtmlRootComponent _root;
        private readonly FakeSessionStorage _sessionStorage;
        public WorkItemViewState State { get; }
        public TestNavigation Navigation { get; }
        public WorkItemReadModel? SelectedItem =>
            (WorkItemReadModel?)typeof(WorkItems).GetField(
                "_selectedWorkItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_activator.Page);
        public Guid? FocusedTreeItemId =>
            (Guid?)typeof(WorkItems).GetField(
                "_focusedTreeItemId", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_activator.Page);
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Send { get; set; }
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> PlanSend { get; set; }
        public object? Panel => _activator.Panel;
        public Versioned<PlanReadModel>? SelectedPlan =>
            (Versioned<PlanReadModel>?)typeof(WorkItems).GetField(
                "_selectedPlan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_activator.Page);
        public string PlanEditorTitleDraft => Field<string>("_titleDraft");
        public string PlanEditorBodyDraft => Field<string>("_bodyDraft");
        public bool ChildRefreshRequired => (bool)typeof(WorkItemChildCreation)
            .GetField("_refreshRequired", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(_activator.ChildCreation!)!;

        public Board(
            Func<HttpRequestMessage, Task<HttpResponseMessage>> send,
            Func<HttpRequestMessage, Task<HttpResponseMessage>>? planSend = null,
            string initialUri = "http://localhost/",
            FakeSessionStorage? sessionStorage = null)
        {
            Send = send;
            PlanSend = planSend ?? (_ => Task.FromResult(PlansResponse([])));
            _sessionStorage = sessionStorage ?? new FakeSessionStorage();
            State = new WorkItemViewState();
            Navigation = new TestNavigation(initialUri);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMudServices();
            services.AddSingleton<IJSRuntime>(new FakeJavaScript(_sessionStorage));
            services.AddSingleton<NavigationManager>(Navigation);
            services.AddSingleton<Microsoft.AspNetCore.Components.WebAssembly.Hosting.IWebAssemblyHostEnvironment>(
                new TestWebAssemblyHostEnvironment());
            services.AddSingleton(State);
            services.AddSingleton<IComponentActivator>(_activator);
            services.AddSingleton(new CylonApiClient(new HttpClient(new Handler(request =>
                request.RequestUri!.AbsolutePath.StartsWith("/api/plans", StringComparison.Ordinal)
                    ? PlanSend(request)
                    : Send(request)))
            {
                BaseAddress = new("http://localhost/")
            }));
            _provider = services.BuildServiceProvider();
            _renderer = new(_provider, _provider.GetRequiredService<ILoggerFactory>());
        }

        public Task<string> BeginAsync() => _renderer.Dispatcher.InvokeAsync(() =>
        {
            _root = _renderer.BeginRenderingComponent<WorkItems>();
            return _root.ToHtmlString();
        });

        public Task<string> InvokeInspectorKeyAsync(string key) =>
        _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = _activator.Panel!;
            var result = panel.GetType().GetMethod("HandleKeyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(panel, [new KeyboardEventArgs { Key = key }]);
            await (Task)result!;
            await _root.QuiescenceTask;
            return _root.ToHtmlString();
        });

        public Task InvokePanelAfterRenderAsync() =>
        _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = _activator.Panel!;
            var result = panel.GetType().GetMethod(
                "OnAfterRenderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(panel, [true]);
            await (Task)result!;
        });

        public Task<string> CompleteAsync() => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            await _root.QuiescenceTask;
            return _root.ToHtmlString();
        });

        public async Task<string> RenderAsync()
        {
            await BeginAsync();
            return await CompleteAsync();
        }

        public Task<string> InvokeAsync(string method, params object?[] args) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = typeof(WorkItems).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                    .Invoke(_activator.Page, args);
                if (result is Task task)
                    await task;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_activator.Page, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> SelectPlanAsync(Guid planId) => InvokeAsync("SelectPlanAsync", planId);

        public Task<string> OpenPlanFromInspectorAsync(Guid planId) =>
            InvokeComponentAsync(_activator.Panel!, "OpenPlanAsync", planId);

        public Task<string> InvokePlanEditorAsync(string method) => InvokeComponentAsync(_activator.PlanEditor!, method);

        public Task<string> InvokePlanEditorBackAsync() =>
            InvokeComponentAsync(_activator.PlanEditor!, "NavigateBackAsync");

        public Task InvokeActionAsync(string method, params object?[] args) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = typeof(WorkItems).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                    .Invoke(_activator.Page, args);
                if (result is Task task)
                    await task;
            });

        public Task<string> NavigatePanelAsync(Guid itemId) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var panel = _activator.Panel!;
                var result = panel.GetType().GetMethod("NavigateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(panel, [itemId]);
                await (Task)result!;
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> NavigateInspectorAsync(WorkItemReadModel item) =>
            InvokeNavigationAsync(_activator.Panel!, "NavigateAsync", item);

        public Task<string> InvokePanelAsync(string method) => InvokeComponentAsync(_activator.Panel!, method);

        public Task<string> InvokeLifecycleAsync(string method) => InvokeComponentAsync(_activator.Lifecycle!, method);

        private Task<string> InvokeComponentAsync(object component, string method) =>
            InvokeComponentAsync(component, method, []);

        private Task<string> InvokeComponentAsync(object component, string method, params object?[] args) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = component.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                    .Invoke(component, args);
                if (result is Task task)
                    await task;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(component, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> NavigatePanelLinkAsync(WorkItemReadModel item) =>
            InvokeNavigationAsync(_activator.Panel!, "NavigateRelatedAsync", item);

        public Task<string> NavigateDetailsLinkAsync(WorkItemReadModel item) =>
            InvokeNavigationAsync(_activator.Details!, "NavigateAsync", item);

        private Task<string> InvokeNavigationAsync(object component, string methodName, WorkItemReadModel item) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = component.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(component, [item]);
                await (Task)result!;
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> SelectPanelTabAsync(string tab) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var panel = _activator.Panel!;
                var result = panel.GetType().GetMethod("SelectTabAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(panel, [tab]);
                await (Task)result!;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(panel, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> InvokePanelTabKeyAsync(string key) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var panel = _activator.Panel!;
                await (Task)panel.GetType().GetMethod("HandleTabKeyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(panel, [new KeyboardEventArgs { Key = key }])!;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(panel, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> SetLifecycleFieldAsync(string name, object? value) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var lifecycle = _activator.Lifecycle!;
                lifecycle.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(lifecycle, value);
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(lifecycle, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> CreateChildAsync(string title) =>
            InvokeChildAsync("CreateAsync", title);

        public Task<string> ReloadChildAsync() => InvokeChildAsync("ReloadAsync", null);

        private Task<string> InvokeChildAsync(string method, string? title) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var child = _activator.ChildCreation!;
                if (title is not null)
                    typeof(WorkItemChildCreation).GetField("_title", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(child, title);
                await (Task)typeof(WorkItemChildCreation).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(child, null)!;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(child, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task<string> DecomposePanelAsync(WorkItemReadModel child) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var lifecycle = _activator.Lifecycle!;
                var fields = new Dictionary<string, object?>
                {
                    ["_recovery"] = WorkRecoveryDecision.Decompose,
                    ["_cause"] = "The attempt needs smaller recovery work.",
                    ["_recommendation"] = "Create a recovery child.",
                    ["_reason"] = "The child isolates the fix.",
                    ["_resolutionIsClear"] = true,
                    ["_children"] = new WorkItemChildSpecification[]
                    {
                        new(Guid.NewGuid(), child.ParentId!.Value, child.Title, child.Description, child.Kind, [], [])
                    }
                };
                foreach (var (name, value) in fields)
                    typeof(WorkItemLifecycle).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(lifecycle, value);
                await (Task)typeof(WorkItemLifecycle).GetMethod(
                    "ReviewFailureAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(lifecycle, null)!;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(lifecycle, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task InvokeAfterRenderAsync() =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = typeof(WorkItems).GetMethod(
                    "OnAfterRenderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_activator.Page, [true]);
                await (Task)result!;
                await _root.QuiescenceTask;
            });

        public Task<string> CurrentHtmlAsync() =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task WaitForStorageAsync() =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                await Task.Yield();
                await _root.QuiescenceTask;
            });

        public void SetPageField<T>(string name, T value) =>
            typeof(WorkItems).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_activator.Page, value);

        public void SetPlanEditorField(string name, object value) =>
            typeof(PlanEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_activator.PlanEditor!, value);

        private T Field<T>(string name) =>
            (T)typeof(PlanEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(_activator.PlanEditor!)!;

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _provider.DisposeAsync();
        }

        private sealed class TestWebAssemblyHostEnvironment :
            Microsoft.AspNetCore.Components.WebAssembly.Hosting.IWebAssemblyHostEnvironment
        {
            public string Environment => "Development";
            public string BaseAddress => "http://localhost/";
        }
    }

    private sealed class Activator : IComponentActivator
    {
        public WorkItems Page { get; private set; } = null!;
        public object? Panel { get; private set; }
        public WorkItemDetails? Details { get; private set; }
        public WorkItemLifecycle? Lifecycle { get; private set; }
        public WorkItemChildCreation? ChildCreation { get; private set; }
        public PlanEditor? PlanEditor { get; private set; }
        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)System.Activator.CreateInstance(componentType)!;
            if (component is WorkItems page)
                Page = page;
            if (component is WorkItemPanel or WorkItemInspectorPane)
                Panel = component;
            if (component is WorkItemDetails details)
                Details = details;
            if (component is WorkItemLifecycle lifecycle)
                Lifecycle = lifecycle;
            if (component is WorkItemChildCreation childCreation)
                ChildCreation = childCreation;
            if (component is PlanEditor planEditor)
                PlanEditor = planEditor;
            return component;
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    private sealed class FakeSessionStorage
    {
        public string? Value { get; set; }
        public bool FailReads { get; set; }
        public bool FailWrites { get; set; }
        public bool ConfirmExpandAll { get; set; } = true;
        public int ExpandAllConfirmationRequests { get; private set; }
        public string? ExpandAllConfirmationMessage { get; private set; }
        public bool ConfirmPlanNavigation { get; set; } = true;
        public int PlanNavigationConfirmationRequests { get; private set; }
        public bool PanelConfigured { get; set; }
        public string? FocusedTabId { get; set; }
        public string? RestoredFocusItemId { get; private set; }
        public List<string[]> StageFocusRequests { get; } = [];

        public string? Load()
        {
            if (FailReads)
                throw new JSException("sessionStorage read failed");
            return Value;
        }

        public void Save(string value)
        {
            if (FailWrites)
                throw new JSException("sessionStorage write failed");
            Value = value;
        }

        public bool Confirm(string message)
        {
            ExpandAllConfirmationRequests++;
            ExpandAllConfirmationMessage = message;
            return ConfirmExpandAll;
        }

        public bool ConfirmPlanDiscard()
        {
            PlanNavigationConfirmationRequests++;
            return ConfirmPlanNavigation;
        }

        public void RestoreFocus(string itemId) => RestoredFocusItemId = itemId;
    }

    private sealed class FakeJavaScript(FakeSessionStorage storage) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            if (identifier == "confirm" && args is [string message])
                return ValueTask.FromResult((TValue)(object)(message.StartsWith("Expand all", StringComparison.Ordinal)
                    ? storage.Confirm(message)
                    : storage.ConfirmPlanDiscard()));

            if (identifier != "import" || args is not [string path] ||
                path is not ("./js/workItemViewState.js" or "./js/workItemPanel.js"
                    or "./js/workItemChanges.js"))
                throw new JSException($"Unexpected JS call: {identifier}");

            return ValueTask.FromResult((TValue)(object)new FakeJavaScriptModule(storage));
        }

    }

    private sealed class FakeJavaScriptModule(FakeSessionStorage storage) : IJSObjectReference
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            object? result = identifier switch
            {
                "loadExpandedState" => storage.Load(),
                "saveExpandedState" when args is [string serialized] => Save(serialized),
                "focusTreeRow" => null,
                "focusStage" when args is [string[] selectors] => FocusStage(selectors),
                "focusPanel" => null,
                "focusTab" when args is [_, string tabId] => FocusTab(tabId),
                "configurePanel" => ConfigurePanel(),
                "releasePanel" => null,
                "restoreWorkItemFocus" when args is [string itemId] => RestoreFocus(itemId),
                "subscribe" => 1,
                "unsubscribe" or "open" or "close" => null,
                _ => throw new JSException($"Unexpected module call: {identifier}")
            };

            return ValueTask.FromResult(result is null ? default! : (TValue)result);
        }

        private object? Save(string value)
        {
            storage.Save(value);
            return null;
        }

        private object? FocusTab(string tabId)
        {
            storage.FocusedTabId = tabId;
            return null;
        }

        private object? FocusStage(string[] selectors)
        {
            storage.StageFocusRequests.Add(selectors);
            return null;
        }

        private object? ConfigurePanel()
        {
            storage.PanelConfigured = true;
            return null;
        }

        private object? RestoreFocus(string itemId)
        {
            storage.RestoreFocus(itemId);
            return null;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string initialUri) => Initialize("http://localhost/", initialUri);
        protected override void NavigateToCore(string uri, bool forceLoad)
        {
            Uri = ToAbsoluteUri(uri).ToString();
        }

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
        }
    }
}
