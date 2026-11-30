# Coding standards

## Domain design

Implement one identity marker on each domain object with identity.

- Use `IAggregateRoot` for objects with an independent write boundary.
- Use `IEntity` for objects that belong to a root.
- Keep both markers empty and independent.

Give each root or entity a typed FluentValidation validator for the object or its state.
Use a factory to construct and validate immutable objects.
Use WorkItem as the reference for mutable roots.
Keep mutable fields in one state value.
Validate proposed state and transition invariants before you replace current state.
Prepare all affected roots before you apply a coordinated transition.
Capture event data after a successful commit in the existing event order.

## Expected failures

Use `Xin.Libs.Results.Result<T>` or `Result<Unit>` for expected domain failures.
Return a typed error that describes the failure.
Use exceptions for programming errors and unexpected failures.

## Persistence

Accept only aggregate roots in the shared `IStore<T, TId>` write contract.
Route entity changes through the owning root.
Preserve stored snapshot fields when you change domain construction.
Use validated factories when you hydrate snapshots.

Use a compact aggregate store and a dedicated reader for knowledge.
Use a projection writer for synchronous SQLite projections.
Keep aggregate changes, synchronous projections, and required outbox entries in the same transaction.
Keep workspace replay and local source synchronization outside the aggregate store.

The Cylon knowledge corpus records these rules under `concept:domain/aggregate-state-pattern` and `concept:framework/store`.

## Verification

Run `dotnet test Cylon.slnx`.
Check domain architecture, domain behavior, and persistence together.
