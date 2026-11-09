# Application framework (Xin.Libs.Framework)

# Messaging

* [Command bus](command-bus.md) - Sends a command to its handler through the middleware pipeline.
* [Query bus](query-bus.md) - Sends a query directly to its handler.
* [Command pipeline](command-pipeline.md) - The order and behavior of the three built-in command middlewares.
* [Handler registration](handler-registration.md) - Dependency injection extension methods for handlers, buses, and middleware.

# Transactions and side effects

* [Unit of work](unit-of-work.md) - The transaction boundary and the execution-depth counter.
* [Events](events.md) - Domain events, the event sink, event handlers, and dispatch.
* [After-commit actions](after-commit-actions.md) - Side effects that run only after a successful command.

# Persistence and contracts

* [Store](store.md) - The generic `IStore<T, TId>` persistence interface.
* [Paged queries](paged-queries.md) - Paging, sorting, and paged response contracts.
* [GuidFactory](guid-factory.md) - The single source of new identifiers.
