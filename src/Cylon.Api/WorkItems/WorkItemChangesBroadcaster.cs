using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Cylon.Api.WorkItems;

internal sealed class WorkItemChangesBroadcaster
{
    private const int SubscriberCapacity = 64;
    private readonly ConcurrentDictionary<Guid, Channel<WorkItemChangeNotification>> _subscribers = new();

    public Subscription Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<WorkItemChangeNotification>(
            new BoundedChannelOptions(SubscriberCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
        _subscribers[id] = channel;
        return new Subscription(this, id, channel);
    }

    public void Publish(WorkItemChangeNotification notification)
    {
        foreach (var channel in _subscribers.Values)
            channel.Writer.TryWrite(notification);
    }

    private void Remove(Guid id)
    {
        if (_subscribers.TryRemove(id, out var channel))
            channel.Writer.TryComplete();
    }

    internal sealed class Subscription(
        WorkItemChangesBroadcaster owner,
        Guid id,
        Channel<WorkItemChangeNotification> channel) : IAsyncDisposable
    {
        private WorkItemChangesBroadcaster? _owner = owner;

        public ChannelReader<WorkItemChangeNotification> Reader => channel.Reader;

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _owner, null)?.Remove(id);
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed record WorkItemChangeNotification(Guid Id, int Version);
