---
type: Architecture Pattern
title: SQLite Knowledge Corpus
description: Local knowledge browsing, retrieval, relationship evidence, and embedding lifecycle.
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
  - id: relationship-commands
    resource: ../../src/Cylon.Application/Knowledge/KnowledgeConceptRelationshipCommandHandler.cs
    title: Explicit relationship mutation handler
  - id: domain
    resource: ../../src/Cylon.Domain/Knowledge/KnowledgeDocumentOperations.cs
    title: Knowledge document mutations
  - id: contracts
    resource: ../../src/Cylon.Application.Contracts/Knowledge/KnowledgeContracts.cs
    title: Knowledge API contracts
  - id: audit
    resource: ../../src/Cylon.Application/Auditing/AuditEventHandler.cs
    title: Knowledge audit event handling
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

SQLite is the authoritative store for knowledge documents, revisions, relationships, source projections, embeddings, and indexing jobs.
It uses WAL mode and a 30-second busy timeout.
The API has no Knowledge bundle import or export routes.
Concept writes do not scan repository paths or parse Markdown links, footnotes, or nested paths into relationships.
The one-time migration from schema version 12 to 13 drops and recreates the Knowledge tables.
It deletes existing Knowledge data and does not backfill metadata or frontmatter.
It preserves plans, work items, and other non-Knowledge data.
Back up the database before the first startup that applies this migration.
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
Document listing applies prefix, exact source-path and tag filtering, binary ordering, and paging in SQLite.
Relationship lists preserve evidence locations, references, revisions, direction, binary ordering, and paging in SQLite.
Path traversal uses server-side adjacency queries, .NET ordinal neighbor ordering, and `Guid.CompareTo` evidence ties.
It respects the caller-provided maximum depth of eight.
Source-impact queries read direct evidence from source-link tables and follow explicit graph edges for downstream candidates.
They exclude retired `derived_from` edges and report incomplete results when depth or 500-item bounds truncate results.
Both traversal APIs report incomplete results when their limits truncate a search.
Shared-source queries use source-link tables and preserve server-side joins, distinct results, binary ordering, and paging without embeddings.
Browse snapshots use the greatest generated change sequence, including indexing changes.
Read APIs expose incomplete content explicitly.
Concept create, update, move, and relationship commands use domain validation, expected revisions, and typed writes through the shared EF context.
These writes update document revisions, aliases, relationship history, change records, indexing jobs, and FTS projections in the same unit of work.
Explicit relationship mutations advance only the source concept revision and preserve the target revision.
An added edge response returns the persisted graph edge, and its evidence revision sets the response ETag.
Each relationship mutation records an edge-history snapshot and a document audit event.
Each mutation queues indexing for the new source revision and refreshes its unchanged FTS fields.
Concept creation accepts optional explicit relationships to existing concepts.
It rejects malformed entries, unknown targets, self-links, and duplicate target-relation pairs.
It stores the new edges with the concept at revision one in the same unit of work.
Graph query, history, and path reads continue to use the relationship tables.
Documents store body-only Markdown, title, description, lifecycle, and a relational concept type.
Concept tags and source links use ordered relational tables; source links can include a citation ID and title.
Revision snapshots preserve these typed fields and links.
FTS indexes title, description, tags, and Markdown body without frontmatter or metadata fields.
SQLite commits document state, immutable document snapshots, change-feed entries, indexing jobs, and audit events atomically.
Concept writes do not require work records or a running embedding model.
Moves preserve prior references as aliases.
Moves archive existing incident edges and update current edge references.
Historical document reads resolve through those aliases.
Historical relationship snapshots are queryable by reference and direction.

# Local semantic retrieval

Semantic and hybrid queries use the configured local Ollama embedding provider.
The provider accepts only HTTP loopback endpoints.
It prefixes documents with `search_document:` and queries with `search_query:`.
It does not send repository content to a remote service.

The API starts a durable indexing worker by default.
EF Core maps indexing jobs, embeddings, and corpus metadata through colocated configurations in the shared scoped context.
Concept writes enqueue revision-bound jobs in the same SQLite transaction as document changes.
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
Knowledge bundle import and export are not implemented.
Source-code references remain links to repository files rather than copied documents.
The reviewed 20-case retrieval suite and its target thresholds are not present in the repository tests.
