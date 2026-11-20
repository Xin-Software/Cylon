# Knowledge domain

The `Cylon.Domain.Knowledge` namespace owns document, relationship, and alias identity and mutation rules.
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

## Markdown and typed fields

The aggregate stores Markdown as an exact string.
It treats the string as the document body and does not parse frontmatter.
Each document stores a title, description, lifecycle, and optional concept type.
Concept documents also store ordered tags and source links.
Source links retain a resource and optional citation ID and title.
The aggregate exposes tags and sources as read-only collections.
Updates replace all typed fields, tags, and source links.

## Relationship evidence and open kinds

`KnowledgeRelationship` is an immutable, revisioned snapshot with a stable `KnowledgeRelationshipId` GUID.
Its `From` and `To` fields use `KnowledgeReference`.
Endpoints can reference missing bundle documents, repository sources, or external resources without stored text.
The domain performs no database existence checks.
Parallel edges, cycles, and self-links remain valid.
Each record has its own identity; endpoints do not define uniqueness.
The relationship mutation API rejects self-links and duplicate endpoint-relation pairs.
Adding or removing an explicit relationship advances the source concept revision.
Relationship mutations leave the target concept revision unchanged.
Relationship mutations record their source revision and caller attribution in document audit history.

`Relation` retains an exact nonempty string, not a closed taxonomy.
Whitespace-only strings fail validation.
`KnowledgeRelationshipOrigin` identifies the evidence boundary:

| Origin | Required imported relation |
| --- | --- |
| `MarkdownLink` | `links_to` |
| `Provenance` | `derived_from` |
| `DirectoryContainment` | `contained_in` |
| `AuthoredAssertion` | Any explicit nonempty relation |
| `InferredProposal` | Any explicit nonempty relation |

`KnowledgeRelationshipOperations.Create` supplies the required relation when an imported caller omits it.
It rejects conflicting imported relation kinds.
A Markdown link cannot establish `depends_on`, `implements`, or another semantic assertion.
An author can explicitly supply those kinds with supporting evidence and the `AuthoredAssertion` origin.
Changing an origin requires an explicit update; events retain the previous origin and evidence.
Relation names such as `contradicts` and `custom:explains` remain producer conventions, not OKF standards.

`KnowledgeEvidence` records a supporting bundle or repository source document, positive document revision, and exact surrounding context.
It requires a nonempty anchor or a valid `KnowledgeTextLocation`.
Locations use positive, inclusive first and last line numbers.
Callers can supply both an anchor and a location.
Anchors can retain heading identifiers or provenance footnote labels without parsing.
An optional `OriginalTarget` preserves the exact imported text, including an empty fragment target.
No string undergoes trimming, case conversion, or Unicode normalization.
External resources can be endpoints but cannot supply revisioned document evidence directly.
Adapters must first project their supporting text into a bundle or repository source document.
Evidence contains only immutable strings and value objects; it accepts no caller-owned collections.

Proposals remain proposals even when their relation name resembles an authored fact.
These models expose no verification field or automatic similarity-to-fact conversion.
The event actor records the producer or author supplied through `KnowledgeMutationContext`.
The domain does not authenticate actors or prove that supporting text justifies a claim.

## Scoped aliases

`KnowledgeAlias` is an immutable, revisioned snapshot with a stable `KnowledgeAliasId` GUID.
It retains an exact nonempty `Name`, `KnowledgeAliasScope`, target reference, origin, and `KnowledgeEvidence`.
Its target can be unresolved or external.
`KnowledgeAliasOrigin` distinguishes `ImportedName`, `AuthoredAssertion`, and `InferredProposal`.
An imported name must represent an explicit extracted name or mapping, not similar wording.
An authored alias represents an explicit mapping with supporting text.
Inferred name proposals never become factual mappings automatically.

`KnowledgeAliasScope.New(repository, nameSpace)` requires two exact nonempty text identifiers.
`Repository` identifies the caller's repository; `Namespace` identifies its symbol or bundle namespace.
These fields do not parse paths or infer scope from a target.
Callers must use one consistent naming contract, including an explicit namespace for repository-wide aliases.
Names and scope equality use ordinal, case-sensitive string equality.
Whitespace-only fields fail validation; other original whitespace remains unchanged.
Multiple records can share a name and scope while pointing to different targets.
No global single-target uniqueness rule or automatic semantic alias mapping exists.

Alias updates can change a name, scope, or target while preserving stable identity.
A previous concept path can remain the alias name when its target changes to a renamed path.
The domain does not perform a document move or a cross-document mapping transaction.

## Relationship and alias operations

`New` validates a supplied snapshot for rehydration without producing events.
`Create` generates a stable ID, starts revision 1, and returns the snapshot with one knowledge-specific creation event.
`Update` requires the current expected record revision and valid mutation context.
It returns a replacement snapshot without modifying the input.
Actual changes increment the revision once and record the supplied UTC time.
A value-equal update returns the original snapshot with no event or timestamp change.
Validation occurs before no-op detection.
Conflicts, invalid values, backwards timestamps, null inputs, and revision overflow fail without changing state.
Record revisions and supporting document revisions are separate values.

`KnowledgeRelationshipCreated` and `KnowledgeAliasCreated` retain complete immutable snapshots.
`KnowledgeRelationshipUpdated` and `KnowledgeAliasUpdated` retain complete previous and replacement snapshots.
These events derive directly from `Event`, not the document-specific `KnowledgeDomainEvent`.
They retain historical evidence, original text, actor, and occurrence time for later persistence.
Event arrays belong to each operation result; snapshots share no mutable evidence with callers.
Immutable records avoid generic aggregate scaffolding and event snapshots avoid historical evidence loss.

## Remaining application, API, and infrastructure work

Application handlers must verify supporting document revisions against loaded documents before accepting authored writes.
Persistence must compare expected record revisions and save snapshots with their events atomically.
Import adapters must extract accurate locations, context, original targets, names, and explicit origins.
Authentication must establish producer identity and prevent inference processes from claiming human verification.
Queries must distinguish proposals and return every ambiguous scoped alias candidate without silently choosing one.
Document moves must update affected mappings and projected edges in one later application transaction.
Persistence must retain historical evidence when current imported projections change or disappear.
Transport adapters must define DTOs and serialization outside these domain contracts.

The domain does not implement storage, search, embeddings, graph traversal, exports, authentication, or jobs.
