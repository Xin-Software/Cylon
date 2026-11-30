using Cylon.Frontend;

namespace Cylon.Tests.Frontend;

public sealed class LatestRequestTests
{
    [Fact]
    public async Task OverlappingLoads_OnlyLatestResponseCanUpdateSelectedResults()
    {
        var requests = new LatestRequest();
        var results = new List<string>();
        var oldResponse = new TaskCompletionSource<string>();
        var latestResponse = new TaskCompletionSource<string>();
        var oldRequest = requests.Begin();
        var oldLoad = ApplyResponseAsync(oldResponse.Task, oldRequest);
        var latestRequest = requests.Begin();
        var latestLoad = ApplyResponseAsync(latestResponse.Task, latestRequest);

        latestResponse.SetResult("selected filter");
        await latestLoad;
        oldResponse.SetResult("stale filter");
        await oldLoad;

        Assert.Equal(["selected filter"], results);

        async Task ApplyResponseAsync(Task<string> response, long request)
        {
            var result = await response;
            requests.TryApply(request, () => results.Add(result));
        }
    }

    [Fact]
    public void StaleLoad_CannotOverwriteCurrentErrorOrLoadingState()
    {
        var requests = new LatestRequest();
        var staleRequest = requests.Begin();
        var latestRequest = requests.Begin();
        var error = "current error";
        var loading = true;

        Assert.False(requests.TryApply(staleRequest, () => error = "stale error"));
        Assert.False(requests.TryApply(staleRequest, () => loading = false));
        Assert.Equal("current error", error);
        Assert.True(loading);

        Assert.True(requests.TryApply(latestRequest, () => loading = false));
        Assert.False(loading);
    }

    [Fact]
    public void Back_InvalidatesPendingPlanDetailSuccessErrorAndFinallyUpdates()
    {
        var requests = new LatestRequest();
        var selectedPlan = "selected plan";
        var error = (string?)null;
        var loading = true;
        var pendingRequest = requests.Begin();
        requests.Invalidate();
        loading = false;

        Assert.False(requests.TryApply(pendingRequest, () => selectedPlan = "stale plan"));
        Assert.False(requests.TryApply(pendingRequest, () => error = "stale error"));
        Assert.False(requests.TryApply(pendingRequest, () => loading = false));
        Assert.Equal("selected plan", selectedPlan);
        Assert.Null(error);
        Assert.False(loading);
    }
}
