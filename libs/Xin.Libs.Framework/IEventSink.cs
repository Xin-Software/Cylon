using System.Collections.Immutable;

namespace Xin.Libs.Framework;

public interface IEventSink
{
    void Add(Event @event);
    void AddRange(IEnumerable<Event> events);
    ImmutableArray<Event> Drain();
    void Clear();
}

public sealed class EventSink : IEventSink
{
    private readonly List<Event> _events = new();

    public void Add(Event @event)
    {
        _events.Add(@event);
    }

    public void AddRange(IEnumerable<Event> events)
    {
        _events.AddRange(events);
    }

    public ImmutableArray<Event> Drain()
    {
        var drainedEvents = _events.ToImmutableArray();
        _events.Clear();
        return drainedEvents;
    }

    public void Clear() => _events.Clear();
}
