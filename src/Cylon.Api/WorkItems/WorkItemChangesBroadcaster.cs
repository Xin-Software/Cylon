using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Cylon.Api.WorkItems;

internal sealed class WorkItemChangesBroadcaster
{
    internal const int SubscriberCapacity = 64;
    private readonly ConcurrentDictionary<Guid, Subscription> _subscribers = new();

    public Subscription Subscribe(Guid projectId = default)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<WorkItemChangeNotification>(
            new BoundedChannelOptions(SubscriberCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
        var overflow = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
        var subscription = new Subscription(this, id, projectId, channel, overflow);
        _subscribers[id] = subscription;
        return subscription;
    }

    public void Publish(WorkItemChangeNotification notification, Guid projectId = default)
    {
        foreach (var subscription in _subscribers.Values)
            if (subscription.ProjectId == projectId) subscription.Publish(notification);
    }

    private void Remove(Guid id)
    {
        if (_subscribers.TryRemove(id, out var subscription))
            subscription.Complete();
    }

    internal sealed class Subscription(
        WorkItemChangesBroadcaster owner,
        Guid id,
        Guid projectId,
        Channel<WorkItemChangeNotification> channel,
        Channel<bool> overflow) : IAsyncDisposable
    {
        private WorkItemChangesBroadcaster? _owner = owner;

        public Guid ProjectId => projectId;
        public ChannelReader<WorkItemChangeNotification> Reader => channel.Reader;
        public ChannelReader<bool> OverflowReader => overflow.Reader;

        internal void Publish(WorkItemChangeNotification notification)
        {
            if (!channel.Writer.TryWrite(notification))
                overflow.Writer.TryWrite(true);
        }

        internal void Complete()
        {
            channel.Writer.TryComplete();
            overflow.Writer.TryComplete();
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _owner, null)?.Remove(id);
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed record WorkItemChangeNotification(Guid Id, int Version, string EventType = "work-item-change");
