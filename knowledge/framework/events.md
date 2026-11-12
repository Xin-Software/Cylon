---
type: Architecture Pattern
title: Events
description: Domain events, the scoped event sink, typed event handlers, and the iterative dispatch loop.
tags: [framework, events, domain-events]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: event
    resource: ../../libs/Xin.Libs.Framework/Event.cs
    title: Event.cs
  - id: work-event
    resource: ../../src/Cylon.Domain/WorkDomainEvent.cs
    title: WorkDomainEvent.cs
  - id: knowledge-event
    resource: ../../src/Cylon.Domain/Knowledge/KnowledgeDocumentEvents.cs
    title: KnowledgeDocumentEvents.cs
  - id: audit
    resource: ../../src/Cylon.Application/Auditing/AuditEventHandler.cs
    title: AuditEventHandler.cs
  - id: sink
    resource: ../../libs/Xin.Libs.Framework/IEventSink.cs
    title: IEventSink.cs
  - id: handler
    resource: ../../libs/Xin.Libs.Framework/IEventHandler.cs
    title: IEventHandler.cs
  - id: dispatch
    resource: ../../libs/Xin.Libs.Framework/Middleware/DispatchEventsMiddleware.cs
    title: DispatchEventsMiddleware.cs
  - id: work-item-notifications
    resource: ../../src/Cylon.Api/WorkItems/WorkItemChangesEventHandler.cs
    title: Post-commit work-item change notifications
  - id: work-item-notification-registration
    resource: ../../src/Cylon.Api/Program.cs
    title: API event-handler registration
  - id: di
    resource: ../../libs/Xin.Libs.Framework/ServiceCollectionExtensions.cs
    title: ServiceCollectionExtensions.cs
---

# Event

`Event` is an abstract record.[^event]
It has one property, `OccurredAtUtc`. The default value is `DateTimeOffset.UtcNow` at construction.
`WorkDomainEvent` derives from `Event` and accepts either a legacy actor ID or a `MutationContext`.[^work-event]
Work event constructors pass that context without accessing its throwing legacy-only getter.
Caller contexts supply immutable attribution and operation time without a legacy actor ID.
Serialization omits absent actor IDs and absent attribution.
Legacy events retain their original payload shape.
Knowledge events support the same caller context alongside existing legacy knowledge contexts.[^knowledge-event]
The audit handler writes payload version 2 for caller events and version 1 for legacy events.[^audit]
Caller audit entries snapshot claims without actor lookup or GUID parsing.
Historical entries retain raw payloads and IDs; missing claims project unknown legacy attribution.
Concept mutations and current bundle imports publish caller-attributed knowledge events.
Import events share the importer transaction with document changes and audit writes.
Knowledge alias and relationship events retain their legacy actor strings.
Work-item lifecycle validation and business snapshot migrations remain separate pending work.
See [work item events](/domain/work-item-mutations.md).

# Event sink

`IEventSink` is a scoped buffer for events.[^sink]

| Member         | Behavior                                         |
|----------------|--------------------------------------------------|
| `Add(event)`   | Appends one event.                               |
| `AddRange(events)` | Appends many events.                         |
| `Drain()`      | Returns all events as an `ImmutableArray` and empties the buffer. |
| `Clear()`      | Empties the buffer.                              |

Domain mutations return events. Application handlers add successful mutation events to the sink.
Plan and work item handlers publish events inside the unit of work.

# Event handlers

* `IEventHandler` is the non-generic interface that the dispatcher calls.[^handler]
* `IEventHandler<TEvent>` is the interface that you implement.
* A default interface method casts the `Event` to `TEvent`.
* A wrong event type returns a failed result. It does not throw.
* `EventHandlerExtensions` is an empty static class.

# Dispatch

`DispatchEventsMiddleware` dispatches events after the command handler succeeds.[^dispatch]

1. Drain the sink. Stop with success when the sink is empty.
2. For each event, resolve handlers for the event type and for each base type up to `Event`.
3. Call each handler once. The middleware removes duplicate handler types.
4. Stop at the first handler failure and return it as the command failure.
5. Repeat from step 1. Handlers can add new events to the sink.
6. Throw `InvalidOperationException` after 25 iterations. This guards against infinite event loops.

Handlers run in sequence, inside the [unit of work](/framework/unit-of-work.md).
The API registers a `WorkDomainEvent` handler that queues work-item notifications for after commit.[^work-item-notifications][^work-item-notification-registration]

# Registration

`AddEventHandlersFromAssembly` registers each handler as a keyed scoped `IEventHandler`.[^di]
The key is the `TEvent` type.
A handler for a base event type also receives derived events.

[^event]: Event.cs
[^work-event]: WorkDomainEvent.cs
[^knowledge-event]: KnowledgeDocumentEvents.cs
[^audit]: AuditEventHandler.cs
[^sink]: IEventSink.cs
[^handler]: IEventHandler.cs
[^dispatch]: DispatchEventsMiddleware.cs
[^work-item-notifications]: WorkItemChangesEventHandler.cs
[^work-item-notification-registration]: Program.cs
[^di]: ServiceCollectionExtensions.cs
