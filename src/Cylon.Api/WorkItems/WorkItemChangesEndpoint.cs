using System.Net.ServerSentEvents;
using Cylon.Api.Projects;
using System.Runtime.CompilerServices;

namespace Cylon.Api.WorkItems;

internal static class WorkItemChangesEndpoint
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/changes", (WorkItemChangesBroadcaster broadcaster, ProjectSelection project, CancellationToken cancellationToken) =>
                TypedResults.ServerSentEvents(StreamAsync(broadcaster, cancellationToken, project.ProjectId)))
            .WithName("StreamWorkItemChanges")
            .WithSummary("Stream committed work-item changes")
            .WithDescription(
                "Stream work-item and plan changes after their transactions commit. Each change event contains " +
                "an ID and version. If a subscriber buffer overflows, a work-item-reset event tells clients to " +
                "refresh authoritative data. A heartbeat event is sent immediately and every 15 seconds.")
            .Produces<WorkItemChangeMessage>(StatusCodes.Status200OK, "text/event-stream")
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
    }

    internal static async IAsyncEnumerable<SseItem<WorkItemChangeMessage>> StreamAsync(
        WorkItemChangesBroadcaster broadcaster,
        [EnumeratorCancellation] CancellationToken cancellationToken, Guid projectId = default)
    {
        await using var subscription = broadcaster.Subscribe(projectId);
        yield return new SseItem<WorkItemChangeMessage>(new(null, null), "heartbeat");

        using var timer = new PeriodicTimer(HeartbeatInterval);
        Task<bool>? notificationReady = null;
        Task<bool>? overflowReady = null;
        Task<bool>? heartbeatReady = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            notificationReady ??= subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
            overflowReady ??= subscription.OverflowReader.WaitToReadAsync(cancellationToken).AsTask();
            heartbeatReady ??= timer.WaitForNextTickAsync(cancellationToken).AsTask();
            var completed = await Task.WhenAny(notificationReady, overflowReady, heartbeatReady);

            if (overflowReady.IsCompleted)
            {
                if (!await overflowReady)
                    yield break;

                overflowReady = null;
                subscription.OverflowReader.TryRead(out _);
                yield return new SseItem<WorkItemChangeMessage>(new(null, null), "work-item-reset");
                continue;
            }

            if (completed == heartbeatReady)
            {
                if (!await heartbeatReady)
                    yield break;

                heartbeatReady = null;
                yield return new SseItem<WorkItemChangeMessage>(new(null, null), "heartbeat");
                continue;
            }

            if (!await notificationReady)
                yield break;

            notificationReady = null;
            while (subscription.Reader.TryRead(out var notification))
            {
                yield return new SseItem<WorkItemChangeMessage>(
                    new(notification.Id, notification.Version),
                    notification.EventType);
            }
        }
    }

    internal sealed record WorkItemChangeMessage(Guid? Id, int? Version);
}
