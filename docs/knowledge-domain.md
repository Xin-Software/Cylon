# Knowledge domain

The `Cylon.Domain.Knowledge` namespace owns document, relationship, and alias identity and mutation rules.
It does not parse Markdown, YAML, or transport formats.

## References and document kinds

`KnowledgeReference` retains the exact value and namespace that the caller supplied.
Its `ToString()` form uses `concept:`, `source:`, or `external:` prefixes.
Concept references do not include `.md`.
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
It remains a standalone domain model; current handlers persist graph edges through Infrastructure.
Its `From` and `To` fields use `KnowledgeReference`.
The domain validates reference values but does not check database existence.
The domain permits parallel edges, cycles, and self-links.
Each record has its own identity; endpoints do not define uniqueness.
Current API writes require existing concept endpoints and reject self-links and duplicate target-relation pairs.
Adding or removing an explicit relationship advances only the source concept revision.
Relationship mutations record the source revision and caller attribution in document audit history.

`Relation` retains an exact nonempty string, not a closed taxonomy.
Whitespace-only strings fail validation.
`KnowledgeRelationshipOrigin` identifies the evidence boundary:

| Origin | Domain relation constraint |
| --- | --- |
| `MarkdownLink` | `links_to` |
| `Provenance` | `derived_from` |
| `DirectoryContainment` | `contained_in` |
| `AuthoredAssertion` | Any explicit nonempty relation |
| `InferredProposal` | Any explicit nonempty relation |

`KnowledgeRelationshipOperations.Create` supplies fixed relation names for the three extraction origins.
It rejects relation names that conflict with those origins.
The current API creates edges with `AuthoredAssertion` and requires an explicit relation.
Concept writes do not extract links, provenance, or directory containment from Markdown or source fields.
A Markdown-link origin cannot establish `depends_on`, `implements`, or another semantic assertion.
An author can supply those relation names with supporting evidence and `AuthoredAssertion`.
Changing an origin requires an explicit update; events retain the previous origin and evidence.
Relation names such as `contradicts` and `custom:explains` remain producer conventions, not standards.

`KnowledgeEvidence` records an internal or repository-source document, positive revision, and exact surrounding context.
It requires a nonempty anchor or a valid `KnowledgeTextLocation`.
Locations use positive, inclusive first and last line numbers.
Callers can supply both an anchor and a location.
Anchors can retain heading identifiers or provenance footnote labels without parsing.
An optional `OriginalTarget` preserves the exact supplied text, including an empty fragment target.
No string undergoes trimming, case conversion, or Unicode normalization.
External resources can be endpoints but cannot supply revisioned document evidence directly.
Adapters must first project their supporting text into a concept or repository source document.
Evidence contains only immutable strings and value objects; it accepts no caller-owned collections.

Proposals remain proposals even when their relation name resembles an authored fact.
These models expose no verification field or automatic similarity-to-fact conversion.
The event actor records the producer or author supplied through `KnowledgeMutationContext`.
The domain does not authenticate actors or prove that supporting text justifies a claim.

## Scoped aliases

`KnowledgeAlias` is an immutable, revisioned snapshot with a stable `KnowledgeAliasId` GUID.
It remains a standalone domain model; current HTTP writes do not persist scoped alias snapshots.
The SQLite store creates simple old-reference aliases when concepts move.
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
These relationship and alias events belong to standalone domain operations, not current HTTP writes.

## Application, API, and infrastructure boundaries

The application resolves relationship IDs and requires existing concept endpoints for explicit writes.
The persistence layer stores document revisions, graph-edge history, move aliases, and indexing work transactionally.
It does not persist the domain's scoped `KnowledgeAlias` snapshots.
The API requires the current quoted source revision for updates, moves, and relationship mutations.
The API treats caller attribution as an unverified claim.
The API does not parse bundle files or derive graph edges from Markdown.

## Concept review history

Concept review records are immutable entries in a separate persistence table.
Each record captures the concept revision, UTC review time, outcome, summary, findings, and caller attribution.
A review does not change the concept revision, content hash, or `UpdatedAt` value.
The review table links each entry to a browse change sequence.
Review changes invalidate browse continuation tokens but do not change the content snapshot.
The review queue reads concepts only and reports whether the latest entry covers the current revision.
Never-reviewed concepts appear first, followed by outdated or unresolved reviews, then current reviews.
The caller must provide the current quoted content revision when recording a review.
The API stores caller attribution as a claim and does not authenticate the caller.

The domain does not implement storage, search, embeddings, graph traversal, exports, authentication, or jobs.
