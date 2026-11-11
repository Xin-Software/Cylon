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
  - id: commands
    resource: ../../src/Cylon.Application/Knowledge/KnowledgeConceptCommandHandlers.cs
    title: Knowledge concept command handlers
  - id: domain
    resource: ../../src/Cylon.Domain/Knowledge/KnowledgeDocumentOperations.cs
    title: Knowledge document mutations
  - id: context
    resource: ../../src/Cylon.Domain/Knowledge/KnowledgeMutationContext.cs
    title: Knowledge mutation attribution context
  - id: events
    resource: ../../src/Cylon.Domain/Knowledge/KnowledgeDocumentEvents.cs
    title: Knowledge document mutation events
  - id: contracts
    resource: ../../src/Cylon.Application.Contracts/Knowledge/KnowledgeContracts.cs
    title: Knowledge API contracts
  - id: import-handler
    resource: ../../src/Cylon.Application/Knowledge/ImportKnowledgeHandler.cs
    title: Current bundle importer command handler
  - id: audit
    resource: ../../src/Cylon.Application/Auditing/AuditEventHandler.cs
    title: Knowledge audit event handling
  - id: reader
    resource: ../../src/Cylon.Infrastructure/Knowledge/KnowledgeBundleReader.cs
    title: Local bundle and source projections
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
The importer reads the configured local `knowledge/` bundle.
It also projects approved Markdown from `docs/` and `tasks/` as read-only source documents.
The projections do not change ownership of those repository files.
The importer validates frontmatter with YamlDotNet.
It preserves the original frontmatter and stores title, description, and tags as searchable metadata.
Anchor-only Markdown links point to the current document.
Central package versions live in `src/Directory.Packages.props`.

The API supports snapshot-bound browsing and search, revision-bound range reads, literal search, and FTS5 keyword search.
Relationship reads preserve evidence references and revisions.
Bounded path and shared-source queries do not require embeddings.
Read APIs expose incomplete content explicitly.
Concept create, update, and move commands use domain validation and expected revisions.
SQLite commits document state, immutable document snapshots, change-feed entries, indexing jobs, and audit events atomically.
Concept mutations and current bundle imports require root caller attribution without actor IDs or actor lookups.
Their HTTP requests accept `human` or `agent` claims with an optional label and do not require `X-Cylon-Client`.
Query-only POST routes require the matching Origin but do not require caller attribution or a client label.
The shared audited-request parser validates writes before the knowledge handlers receive them.
Application commands retain explicit legacy actor contexts for existing internal compatibility.
Caller audit events use payload version 2 and preserve supplied claims and operation time.
Caller-attributed imports publish per-document change events inside the same unit of work.
Unchanged imports publish no change events.
Caller-attributed revision rows use `unknown` in the legacy actor column; audit entries retain the caller claim.
The revision read model preserves the legacy `Actor` field and exposes attribution.
It loads the document's audit entries once and selects the latest entry for each revision.
When attribution is unavailable, the read model reports unknown legacy attribution.[^revision-attribution]
Legacy knowledge events and revision rows retain their original actor values and payloads.
The importer requires a valid supplied context and does not invent a caller or human claim.
Knowledge alias and relationship mutations retain their existing legacy context.
Concept writes do not require work records or a running embedding model.
Moves preserve prior references as aliases and update current edge references.
Bundle imports ignore old paths that now resolve through move aliases.
Changed links to aliased paths resolve to the current document reference.
Historical document reads resolve through those aliases.
Historical relationship snapshots are queryable by reference and direction.
Source-impact queries return direct source evidence and bounded downstream paths.

# Attribution schema upgrades

The schema initializer upgrades version 6 through version 10 in one transaction.[^attribution-migrations]
Version 7 preserves audit rows while allowing null actor IDs.
Version 8 removes the execution actor foreign key and permits null executor IDs.
Version 9 removes review actor foreign keys and permits null executor and reviewer IDs.
Version 10 adds the `audit_entries_aggregate_sequence` index for document audit lookups.[^audit-index]
The index covers aggregate type, aggregate ID, and sequence.
Schema validation checks the index definition.
The migrations copy existing payloads and restore immutable-record triggers.
When the initial version is below 9, the initializer checks execution and review foreign keys before commit.

# Local semantic retrieval

Semantic and hybrid queries use the configured local Ollama embedding provider.
The provider accepts only HTTP loopback endpoints.
It prefixes documents with `search_document:` and queries with `search_query:`.
It does not send repository content to a remote service.

The API starts a durable indexing worker by default.
Imports enqueue revision-bound jobs in the same SQLite transaction as document changes.
The worker claims jobs, stores vectors for current revisions, and retries model failures at most three times.
Stale claims cannot overwrite a newer document revision.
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

Knowledge import and concept routes do not use `X-Cylon-Client` for attribution.
Optional authored relationship writes and OKF export are not implemented.
Source-code references remain links to repository files rather than copied documents.
The reviewed 20-case retrieval suite and its target thresholds are not present in the repository tests.

[^revision-attribution]: `KnowledgeMutationContext.cs:11-15`; `SqliteKnowledgeCorpusStore.cs:1104-1148,1814-1840`; `KnowledgeContracts.cs:225-232`; `AuditEventHandler.cs:17-55`.
[^attribution-migrations]: `SqliteDatabase.cs:23-35,197-318,436-449`.
[^audit-index]: `SqliteDatabase.cs:297-306,406-416,681-684`; `SqliteKnowledgeCorpusStore.cs:1091-1148`.
