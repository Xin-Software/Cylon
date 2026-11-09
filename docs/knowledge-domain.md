# Knowledge domain

The `Cylon.Domain.Knowledge` namespace owns knowledge document identity and mutation rules.
It does not parse Markdown, YAML, or transport formats.

## References and document kinds

`KnowledgeReference` retains the exact value and namespace that the caller supplied.
Its `ToString()` form uses `concept:`, `source:`, or `external:` prefixes.
Concept bundle paths do not include `.md`.
Repository source references use relative repository paths.
External references require an absolute URI.
The domain does not normalize paths or URI strings.

Concept paths cannot use the reserved final names `index` or `log`.
Index references must end in `index`.
Log references must end in `log`.
These names remain reserved for their corresponding document kinds.

`KnowledgeDocumentKind` defines `Concept`, `Index`, `Log`, and `Source`.
Concepts require a nonempty `ConceptType`.
Indexes and logs do not require a type.
`Source` documents represent read-only repository projections.
`KnowledgeDocument.New` can rehydrate them.
Knowledge creation and update operations reject source writes.

## Lifecycle, identity, and revisions

`KnowledgeDocumentId` is a stable GUID identity.
`Reference` is the namespaced public identity.
Creation starts at revision 1 and defaults lifecycle to `Stable`.
Lifecycle does not depend on review or verification metadata.

`KnowledgeDocument.New` validates rehydrated state and emits no events.
`KnowledgeDocumentOperations.Create` creates knowledge documents and returns a creation event.
`KnowledgeDocumentOperations.Update` requires the current expected revision.
An actual change increments the revision once and records the supplied UTC time.
A no-op preserves revision, timestamp, and events.
Conflicts, invalid state, backwards times, and revision overflow fail without changing state.

Mutation context records an OKF-style actor string and an explicit UTC `DateTimeOffset`.
It does not depend on work actors, work records, or reviews.
Knowledge events derive from `Event` through `KnowledgeDomainEvent`.

## Markdown and metadata

The aggregate stores Markdown as an exact string.
It applies no size limit or content parsing.
Metadata uses a read-only dictionary of cloned `JsonElement` values.
This keeps unknown JSON metadata without a fixed taxonomy or caller-owned mutable aliases.

Transport adapters must parse OKF syntax outside the domain.
They must map `type` and lifecycle fields to `ConceptType` and `Lifecycle`.
They must pass other metadata through unchanged.
The domain treats the `verified` metadata key as evidence tied to current content.
When Markdown changes, the update removes `verified` from current metadata.
The update event retains the previous content and metadata for historical persistence.
Metadata-only changes do not clear verification unless the caller removes it.

The domain does not implement storage, search, embeddings, graph traversal, exports, authentication, or jobs.
