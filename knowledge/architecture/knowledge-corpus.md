---
type: Architecture Pattern
title: SQLite Knowledge Corpus
description: Local knowledge import, browsing, retrieval, relationship evidence, and embedding lifecycle.
tags: [architecture, knowledge, sqlite, retrieval, embeddings]
sources:
  - id: database
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteDatabase.cs
    title: SQLite schema and migrations
  - id: store
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteKnowledgeCorpusStore.cs
    title: Knowledge corpus persistence and retrieval
  - id: context
    resource: ../../src/Cylon.Infrastructure/Persistence/SqlitePersistenceContext.cs
    title: Shared SQLite EF Core context
  - id: indexing-job-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeIndexingJobModel.cs
    title: Knowledge indexing job persistence mapping
  - id: embedding-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeEmbeddingModel.cs
    title: Knowledge embedding persistence mapping
  - id: corpus-meta-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeCorpusMetaModel.cs
    title: Knowledge corpus metadata persistence mapping
  - id: edge-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeEdgeModel.cs
    title: Current relationship edge mapping
  - id: edge-history-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeEdgeHistoryModel.cs
    title: Archived relationship edge mapping
  - id: change-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeChangeModel.cs
    title: Knowledge change sequence mapping
  - id: document-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeDocumentModel.cs
    title: Knowledge document persistence mapping
  - id: fts-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeFtsModel.cs
    title: FTS5 search and projection mapping
  - id: commands
    resource: ../../src/Cylon.Application/Knowledge/KnowledgeConceptCommandHandlers.cs
    title: Knowledge concept command handlers
  - id: domain
    resource: ../../src/Cylon.Domain/Knowledge/KnowledgeDocumentOperations.cs
    title: Knowledge document mutations
  - id: contracts
    resource: ../../src/Cylon.Application.Contracts/Knowledge/KnowledgeContracts.cs
    title: Knowledge API contracts
  - id: audit
    resource: ../../src/Cylon.Application/Auditing/AuditEventHandler.cs
    title: Knowledge audit event handling
  - id: reader
    resource: ../../src/Cylon.Infrastructure/Knowledge/KnowledgeBundleReader.cs
    title: Submitted Markdown and YAML parsing
  - id: imports
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteKnowledgeImportStore.cs
    title: Captured previews, snapshots, provenance, and atomic apply
  - id: import-preview-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeImportPreviewModel.cs
    title: Captured preview persistence mapping
  - id: import-provenance-model
    resource: ../../src/Cylon.Infrastructure/Persistence/Models/KnowledgeImportProvenanceModel.cs
    title: Per-document import provenance persistence mapping
  - id: import-handlers
    resource: ../../src/Cylon.Application/Knowledge/KnowledgeImportHandlers.cs
    title: Import command and cleanup transaction boundaries
  - id: import-contracts
    resource: ../../src/Cylon.Application.Contracts/Knowledge/KnowledgeImportContracts.cs
    title: Submission and preview contracts
  - id: cleanup
    resource: ../../src/Cylon.Api/Knowledge/KnowledgeImportCleanupBackgroundService.cs
    title: Scheduled captured-content expiry
  - id: embedding
    resource: ../../src/Cylon.Infrastructure/Knowledge/OllamaKnowledgeEmbeddingService.cs
    title: Loopback-only embedding provider
  - id: worker
    resource: ../../src/Cylon.Api/Knowledge/KnowledgeIndexingBackgroundService.cs
    title: Durable background indexing
  - id: api
    resource: ../../src/Cylon.Api/Knowledge/KnowledgeEndpointRegistration.cs
    title: Knowledge HTTP endpoints
  - id: human-docs
    resource: ../../docs/knowledge-api.md
    title: Knowledge API documentation
---

# Storage and browsing

SQLite is the authoritative store for imported knowledge documents, revisions, relationships, source projections, embeddings, and indexing jobs.
It uses WAL mode and a 30-second busy timeout.
Imports accept explicit paths and exact UTF-8 Markdown under a declared repository-relative bundle root.
The server does not read neighboring files, copy source documents, or fetch URLs.
The legacy configured-directory command, reader, and overwrite operation no longer exist.
Previously stored source projections remain readable.
YamlDotNet preserves structured frontmatter, including unknown keys and typed scalar values.
Markdig projects Markdown links with their actual evidence locations.
The importer preserves the original frontmatter and searchable title, description, and tags.
Anchor-only Markdown links point to the current document.
Central package versions live in `src/Directory.Packages.props`.

The API supports snapshot-bound browsing and search, revision-bound range reads, literal search, and FTS5 keyword search.
Search reads use the shared EF Core context and keep scope filters and literal or keyword paging in SQLite.
Literal search uses SQLite lowercase substring matching without wildcard interpretation.
Keyword search passes escaped terms to the FTS5 table-valued function.
Its explicit `bm25()` rank selection preserves the original scoring even when the index has another rank configuration.
Keyword ties use SQLite binary reference order.
Semantic and hybrid ranking retain their existing scoped vector scan and .NET ordinal tie order.
Search diagnostics count current embeddings and report indexing and source warnings.
Document, revision, alias, legacy source, relationship edge, edge-history, and change-sequence reads use the shared EF Core context.
The SQLite initializer remains responsible for the schema.
Document listing applies prefix filtering, binary ordering, and paging in SQLite.
Relationship lists preserve evidence locations, references, revisions, direction, binary ordering, and paging in SQLite.
Path traversal uses server-side adjacency queries, .NET ordinal neighbor ordering, and `Guid.CompareTo` evidence ties.
It respects the caller-provided maximum depth of eight.
Source-impact traversal stops after eight levels or 500 candidates.
Both traversal APIs report incomplete results when their limits truncate a search.
Shared-source queries preserve server-side joins, distinct results, binary ordering, and paging without embeddings.
Browse snapshots use the greatest generated change sequence, including indexing changes.
Import-preview snapshots use the greatest non-indexing sequence, so indexing-only progress does not invalidate previews.
Read APIs expose incomplete content explicitly.
Concept create, update, and move commands use domain validation, expected revisions, and typed writes through the shared EF context.
These writes update document revisions, aliases, relationship history, change records, indexing jobs, and FTS projections in the same unit of work.
Relationship-history archival uses bounded pages in SQLite storage order.
SQLite commits document state, immutable document snapshots, change-feed entries, indexing jobs, and audit events atomically.
Concept writes do not require work records or a running embedding model.
Moves preserve prior references as aliases and update current edge references.
Bundle imports ignore old paths that now resolve through move aliases.
Changed links to aliased paths resolve to the current document reference.
Historical document reads resolve through those aliases.
Historical relationship snapshots are queryable by reference and direction.
Source-impact queries return direct source evidence and bounded downstream paths.

# Captured import lifecycle

`POST /api/knowledge/imports` captures a durable preview and returns 201 with `Location`.
It accepts `submissionId`, `bundleRoot`, and document `path`/`content` pairs.
Legacy empty-object and confirmation-only requests cannot mutate the corpus.
Preview creation changes no corpus documents, revisions, relationships, search indexes, or indexing jobs.
GET by submission ID returns `previewed`, `applied`, `stale`, or `expired` status after restarts.
Apply requires caller attribution in the JSON body at the submission's `/apply` URL.
Retries retain the original submission identity and committed outcome.
Reusing an ID with different canonical input returns 409.

Versioned fingerprints hash length-prefixed UTF-8 roots and ordinal-sorted path/content pairs with SHA-256.
Markdown equality preserves whitespace and line endings.
Structured metadata comparisons ignore object-key order.
Document kind, type, lifecycle, and projected relationship differences cause conflicts.
Conflicts at current references block the entire apply.
Alias paths cannot replace moved documents.
Canonical relationship targets resolve aliases while original targets remain evidence.
Unresolved targets produce visible warnings without blocking an otherwise valid apply.
Imported links remain separate from authored assertions and inferred proposals.

The apply transaction checks a corpus-wide content snapshot before writing.
It covers document identity and content, metadata, kind, type, lifecycle, aliases, relationships, and non-indexing changes.
Typed EF Core projections keep the existing fingerprint format, so pending previews remain usable across builds.
Unrelated content changes also invalidate previews.
Indexing-only progress does not invalidate previews.
Apply checks expiration before staleness and checks staleness before conflicts.
Apply returns 409 for stale previews, 410 for expired previews, and 429 for unavailable pending capacity.
Identical documents keep their identities, revisions, timestamps, and audit history.
New documents use the existing revision, audit-log, indexing, and FTS transaction boundaries.
Per-document provenance retains relative paths, bundle roots, content hashes, caller claims, and import times.
Later concept editing resolves links against that captured root without requiring source files.

`Cylon:Knowledge:Imports` configures request, content, document, count, path, pending-content, and lifetime limits.
Defaults are 16 MiB per request, 10 MiB total content, 1 MiB per document, and 1,000 documents.
Paths and roots allow 512 UTF-8 bytes.
Pending captured content allows 50 MiB per database without evicting valid previews.
Previews expire after 24 hours by default.
Cleanup runs at startup and each minute, independently of embeddings.
Import requests also expire captured input.
Applied, stale, and expired previews release their captured content.
Compact outcomes and provenance remain indefinitely.
Preview capture, status reads, cleanup, and apply use the shared scoped EF Core context and SQLite unit of work.
Apply shares typed document and FTS writes with concept commands.
The store saves generated change sequences before it reads the outcome snapshot in the same transaction.
The final update stores the outcome and releases the payload atomically with document, provenance, and audit changes.
The SQLite initializer still owns the schema, and this persistence change needs no data rewrite or corpus reimport.

# Local semantic retrieval

Semantic and hybrid queries use the configured local Ollama embedding provider.
The provider accepts only HTTP loopback endpoints.
It prefixes documents with `search_document:` and queries with `search_query:`.
It does not send repository content to a remote service.

The API starts a durable indexing worker by default.
EF Core maps indexing jobs, embeddings, and corpus metadata through colocated configurations in the shared scoped context.
Imports enqueue revision-bound jobs in the same SQLite transaction as document changes.
The worker claims jobs in short SQLite writer transactions, then runs embedding inference outside every transaction.
Claim attempt guards, revision checks, and atomic vector publication prevent stale work from changing current status.
Vector BLOBs retain the existing `Buffer.BlockCopy` float encoding.
Model metadata, embedding status, vectors, and indexing change-feed entries publish in one transaction.
Model failures retry at most three times, and abandoned claims recover after five minutes in batches of at most 64.
Selected job IDs drive set-based job updates, primary-key document updates, and bounded change-feed reads.
Claim, publish, and fail calls clear tracked indexing entities on every exit, including rollback paths.
Literal and keyword search remain available while embeddings are pending or failed.

The target host has `nomic-embed-text:latest` installed with digest `0a109f422b47e3a30ba2b10eca18548e944e8a23073ee3f3e947efcf3c45e59f`.
The model reports 768 dimensions and a 2048-token context.
A local benchmark embedded 37 Markdown files from `knowledge/` and one query in 11.991 seconds.
The work-item-versioning concept ranked first with cosine score 0.7884.
The loaded model used 335 MB and 100% GPU according to `ollama ps`.
The measured time combines document and query embedding.
Separate warm query and database latency remain unmeasured.
These measurements describe one host and one corpus snapshot.

The SQLite metadata records the configured model tag and vector dimension.
The model digest is not currently verified or stored by the application.
The current index uses one vector per concept or approved source document.
It does not split oversized documents into chunks.
Ollama embedding requests disable truncation, so oversized inputs fail instead of publishing partial-content vectors.
An embedding error remains visible and does not imply semantic coverage.
Retrieval scores indicate similarity, not factual confidence.

# Current implementation limits

Mutation audit entries record caller-supplied kind and optional label claims.
The claims do not authenticate callers or load configured actors.
Optional authored relationship writes and OKF export are not implemented.
Source-code references remain links to repository files rather than copied documents.
The reviewed 20-case retrieval suite and its target thresholds are not present in the repository tests.
