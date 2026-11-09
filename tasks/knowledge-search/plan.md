# Implementation Plan: SQLite Knowledge Corpus

## Goal

Make SQLite the authoritative knowledge store.
Give agents semantic search, keyword search, metadata filters, and link traversal.
Preserve Open Knowledge Format v0.2 import and export.

The corpus design must extend agent capabilities throughout its lifecycle, not just preserve documents during migration.
Knowledge availability and retrieval freedom are continuous requirements for new, changed, and historical content.
Treat any demonstrated reduction in access, correctness, or task effectiveness as a release blocker.
Measure against the file-based workflow, not just keyword search inside SQLite.
No benchmark proves universal equivalence; keep regression tests as the corpus and agent clients change.

The user selected database ownership, not a disposable index over Markdown files.
The user requested this separate plan.
This plan does not change the existing domain implementation plan.

## Current corpus

The [knowledge bundle](../../knowledge/index.md) contains concepts, directory indexes, and an update log.
Concepts contain YAML metadata, Markdown bodies, source references, and links.
For example, [work item versioning](../../knowledge/domain/work-item-versioning.md) contains provenance and verification metadata.

Count and validate the current documents at migration time.
Do not assume the earlier count remains current.

## Capability preservation contract

Agents must retain these capabilities without embeddings or an available model.

| Existing capability | SQLite design requirement |
|---------------------|---------------------------|
| List files and browse directories. | List every document kind, browse path prefixes, and read directory indexes. |
| Read a complete file or a line range. | Read original text with revision-bound ranges and explicit continuation. |
| Search exact strings, punctuation, or patterns. | Provide literal search; retain regex search through a current export and existing repository tools. |
| Follow links and understand their surrounding text. | Preserve link text, anchors, document context, and incoming/outgoing edges. |
| Inspect citations and source code. | Resolve source references to approved files, retaining locations and freshness information. |
| Read historical changes. | Expose revision history and retain reviewable OKF snapshots. |
| Edit knowledge without a running inference model. | Permit validated API writes independently of embedding generation. |
| Read plans and repository documentation. | Search approved source documents alongside concepts without changing their ownership. |
| Use ordinary file tools when MCP fails. | Provide the CLI and dated, read-only export snapshots with explicit freshness state. |

Pagination must allow exhaustive enumeration, not just retrieval of the most relevant results.
Bind continuation tokens to a database snapshot or revision.
Report changed snapshots explicitly rather than silently skipping results.
Never hide truncated content behind a complete-looking response.

Default browsing and exact reads must include drafts, deprecated concepts, and stale documents.
Search defaults must not silently exclude these documents.
Report warnings and let agents request explicit filters.

## Continuous knowledge availability

Storage completeness, discoverability, and contextual understanding are separate requirements.
A document can exist in SQLite yet remain effectively unavailable through a narrow retrieval interface.
Successful import and high search scores do not establish corpus effectiveness.

Apply these requirements to every future document and every retrieval change.

| Degradation mechanism | Required design protection |
|-----------------------|----------------------------|
| New knowledge waits for embedding generation. | Make committed text immediately readable, browsable, and searchable through literal and keyword modes. |
| Ranking hides rare facts or contrary evidence. | Preserve exhaustive search and browsing independently of ranking, with explicit filters and scope. |
| Chunks separate a rule from its exception. | Return headings, locations, and parent access; permit surrounding-range and complete-document reads. |
| A schema cannot represent an unfamiliar concept. | Retain arbitrary Markdown and unknown metadata; require no fixed domain taxonomy. |
| Top-ranked summaries become the only visible knowledge. | Keep original evidence accessible; label summaries and never replace documents with embeddings or summaries. |
| Explicit links omit relationships an agent could discover. | Let agents search across the whole approved corpus; do not restrict discovery to recorded graph edges. |
| Related documents require excessive tool calls. | Support bounded batch reads with per-document completeness and continuation information. |
| Search results imply exhaustive knowledge. | Report searched scope, snapshot, index coverage, and unavailable sources without claiming ranking is exhaustive. |
| Model or ranking updates change what agents can find. | Re-run capability and relevance tests before deployment; retain independent literal and browsing access. |
| The corpus grows beyond tested limits. | Test many documents, long documents, sparse facts, and deep relationships; preserve complete pagination. |

Allow agents to start with browsing, exact search, semantics, or links.
Do not force a search-first workflow or a single mandatory retrieval strategy.
Tool limits bound individual responses, not the total authorized knowledge an agent can reach.
Snapshots and continuation must let agents gather complete evidence across multiple calls.

Publish an availability report for the corpus.
Distinguish committed documents, current keyword coverage, current embedding coverage, and source-refresh failures.
Embedding failures must not block knowledge publication or hide affected documents from non-semantic access.

Test continuing effectiveness after ordinary writes, document moves, source updates, corpus growth, and model replacement.
The original corpus is one test fixture, not the permanent definition of available knowledge.
Record expected evidence for newly authored concepts and add difficult retrieval cases as they arise.
Investigate architectural restrictions even when no existing baseline test exposes them.

## Repository context coverage

The [domain plan](../plan.md) contains confirmed decisions absent from the earlier knowledge corpus.
Migration alone does not make those decisions searchable.

Index approved plans and documentation as source documents with repository paths, text, and hashes.
These files remain authoritative in the repository.
Their database copies are read-only projections, not editable knowledge concepts.
Keep source document IDs separate from bundle concept IDs.
Show whether a result describes implemented behavior, a confirmed decision, or a proposal.
Preserve contradictory or outdated evidence with warnings; do not merge it into an invented consensus.

Refresh these source projections before claiming a search covers current repository documentation.
If refresh fails, report which sources are unavailable or stale.
Do not automatically turn source code into duplicate concept documents.
Keep code accessible through source references and the agent's existing repository tools.

## Important distinction

SQLite storage does not create semantic search.
An embedding model converts document text and questions into vectors.
A retrieval component compares those vectors.
SQLite stores the documents, vectors, relationships, metadata, and keyword index.

A database-only corpus is not itself an OKF bundle.
Its exported Markdown directory must meet OKF conformance.

## Assumptions

- Start with one local repository and one database.
- Keep inference local. Do not send repository content to external embedding services.
- Integrate knowledge into the existing API, application, domain, contracts, and infrastructure layers.
- Keep knowledge and work tracking as separate domain areas within the application.
- Support concurrent readers and serialize database writes.
- Start with document-level embeddings because the current corpus is small.
- Split oversized documents when model input limits require it, or retrieval tests show a need.

## Proposed architecture

```text
Agent / optional CLI or MCP adapter
                  |
                  v
              Cylon.Api
                  |
                  v
      Cylon.Application knowledge commands and queries
             |                 |
             v                 v
   Cylon.Domain knowledge   Retrieval orchestration
             |                 |
             +--------+--------+
                      v
       Cylon.Infrastructure knowledge persistence
                      |
                      v
         Shared SQLite database
    Knowledge tables + work tables + audit log
                      |
          FTS5 / edges / local embeddings
```

Implement end-to-end HTTP operations through the existing API first.
CLI and MCP clients, if included, call the API rather than opening SQLite.
Keep adapters thin; do not duplicate application policies or retrieval logic.
Do not add a user interface.

## API integration decisions

The user selected shared SQLite persistence and reference-only links to work records.
Work items manage work; the knowledge corpus helps agents understand the project.
They are separate domain areas, not stages of one approval process.

OKF does not impose review.
Publish validated knowledge changes immediately, preserving provenance, revisions, and declared lifecycle metadata.
Do not require a work item, execution, or review to create or modify knowledge.
An optional reference to a work record provides context, not approval or verification.
Do not infer human verification from successful API writes, work completion, or audit entries.

The existing application includes command handlers, domain events, transactional audit handling, and SQLite persistence.
The existing API currently hosts template endpoints and has no application-layer references.
Wire it into the existing layers rather than creating another knowledge service.
Inspect current code again before implementation because other work is changing these layers.

### Layer responsibilities

| Layer | Responsibility |
|-------|----------------|
| `Cylon.Api` | Authenticate callers, validate transport input, expose OpenAPI contracts, and map application results to HTTP responses. |
| `Cylon.Application.Contracts` | Define knowledge requests, responses, pagination, completeness indicators, and structured errors. |
| `Cylon.Application` | Handle knowledge commands and queries; orchestrate retrieval, revision checks, exports, and indexing requests. |
| `Cylon.Domain` | Own knowledge identity, mutation invariants, relationship evidence, and knowledge-specific domain events. |
| `Cylon.Infrastructure` | Implement SQLite stores, FTS5, graph queries, source inspection, local embeddings, and durable indexing jobs. |

Place knowledge code in its own namespace and folders in each layer.
Reuse framework command/query buses and result conventions.
Use the unit of work for knowledge mutations and same-transaction audit writes.
Do not wrap long embedding inference or external source inspection in a database write transaction.
Existing GUID-based audit identities and path-based public concept IDs need an explicit mapping.
Use a stable internal knowledge aggregate ID while retaining namespaced public references and move aliases.

### Advantages to include

| API advantage | Included behavior |
|---------------|-------------------|
| Consistent retrieval | All clients use the same search modes, filters, evidence expansion, and completeness contracts. |
| Safer knowledge writes | Enforce metadata invariants, expected revisions, atomic projections, and authenticated actor attribution. |
| Reliable retries | Honor scoped idempotency keys for creation, imports, and other non-idempotent commands. |
| Durable enrichment | Queue embedding jobs transactionally and resume pending work after process restarts. |
| Stable agent contracts | Publish OpenAPI schemas and consistent HTTP errors without exposing SQLite implementation details. |
| Efficient context assembly | Support batch reads and context packages through one application query without duplicate client logic. |
| Observable retrieval | Measure coverage, latency, failures, and indexing lag without logging question content by default. |
| Shared transaction support | Commit knowledge, graph projections, revisions, feed entries, and audit evidence together. |
| Future clients | Let MCP, CLI, and other clients reuse the same application behavior through HTTP. |

No API policy may quietly exclude authorized knowledge or make semantic search mandatory.
Server limits must offer continuation, explicit errors, or a documented alternative route.
Deploy the API locally first; remote exposure requires an explicit authentication and transport-security design.
Do not accept a caller-supplied actor ID as authenticated identity.

### HTTP contract outline

Use a knowledge-specific route prefix, provisionally `/knowledge`.
Keep these routes separate from work-tracking endpoints.

| Operation | Proposed route |
|-----------|----------------|
| Browse documents | `GET /knowledge/documents` |
| Read a document or revision-bound range | `GET /knowledge/documents/by-reference?reference=...` |
| Search with filters and diagnostics | `POST /knowledge/search` |
| Assemble batches or context packages | `POST /knowledge/context` |
| Read relationships and evidence paths | `POST /knowledge/relationships/query` |
| Resolve aliases and inspect facets | `GET /knowledge/aliases` and `GET /knowledge/facets` |
| Read changes and availability | `GET /knowledge/changes` and `GET /knowledge/status` |
| Create a concept | `POST /knowledge/concepts` |
| Update a concept | `PUT /knowledge/concepts/{internalId}` |
| Read history | `GET /knowledge/concepts/{internalId}/revisions` |
| Import/export OKF | `POST /knowledge/imports` and `POST /knowledge/exports` |

Read-only POST operations permit structured requests; they do not mutate knowledge.
Use opaque revision ETags and `If-Match` for updates.
Map stale preconditions to HTTP 412 and conflicting operations to HTTP 409.
Use structured Problem Details for failures, with stable error codes.
Bind idempotency keys to caller scope, operation, and payload hash.
Reject key reuse with different content and replay the committed result for matching retries.
Keep successful knowledge publication separate from pending embedding availability.

Persist indexing requests with content changes.
Claim jobs safely, retry with bounded backoff, and expose terminal failures.
Publish vectors only for matching content revisions.
Do not rely solely on best-effort after-commit actions for durable indexing.

API-host outages affect all thin clients.
An HTTP CLI does not provide an independent fallback when the API is down.
Retain dated OKF snapshots for read access and test host restart plus database restoration.
State clearly when only a previous snapshot is available.
Do not restore direct agent database access as an undocumented fallback.

## Storage model

Extend the existing application SQLite database with knowledge-specific tables and schema migrations.
Share transactional infrastructure while keeping knowledge and work models separate.
Do not add knowledge rules to work-item mutations.
References to work records remain optional and do not control knowledge publication.
Indexing workers need fresh scopes and must not reuse request-owned transactions.

| Table | Purpose |
|-------|---------|
| `documents` | Store the bundle path, document kind, original Markdown, metadata JSON, revision, and content hash. |
| `source_documents` | Store read-only projections of approved repository documentation, with paths, original text, hashes, and refresh state. |
| `document_revisions` | Preserve prior content, actor, time, and operation for each committed change. |
| `sources` | Store provenance entries, their original resource strings, and source freshness checks. |
| `edges` | Store directed relationships, endpoint references, relation kinds, evidence, anchors, and unresolved targets. |
| `aliases` | Map scoped alternative names and exact symbol references to documents, retaining origin and ambiguity. |
| `changes` | Record committed corpus changes with monotonic sequence numbers, operations, affected references, and revisions. |
| `indexing_jobs` | Persist revision-bound indexing requests, processing state, attempts, and explicit failures. |
| `embeddings` | Store vectors, document hashes, model identity, dimensions, and indexing state. |
| `documents_fts` | Index titles, descriptions, tags, and complete text across document kinds and approved source documents. |
| `corpus_meta` | Store database schema version, OKF version, and embedding configuration. |

Use bundle-relative concept paths as public IDs, without the `.md` suffix.
Use separate document kinds for concepts, indexes, and logs.
Do not treat reserved filenames as ordinary concepts.

Preserve the original document text for unchanged import/export round trips.
Preserve unknown frontmatter fields when an agent edits a concept.
Metadata JSON and searchable columns are projections of the same document, not separate authorities.
Validate and update all projections in one transaction.

Keep original source paths and link strings.
Resolve them against the original document path and bundle location.
Export the original directory layout so relative source paths retain their meaning.
Treat missing links as unresolved edges, not import errors.
Retain Markdown link context and source footnote labels so structured projections do not erase relationship meaning.
A document move must preserve old-ID resolution and refresh relative paths and incoming links atomically.

## Relationship-based retrieval

Extend the planned link table into an edge table.
Do not build a separate graph database or duplicate relationship store.
SQLite indexes and recursive queries can support the initial graph operations.

### Edge records

| Field | Meaning |
|-------|---------|
| `id` | Stable identity for the relationship record. |
| `from_ref`, `to_ref` | Namespaced document IDs or canonical resource references. |
| `relation` | Relationship kind; initially `links_to`, `contained_in`, and `derived_from`. |
| `origin` | Explicit link, provenance entry, directory structure, authored assertion, or inferred proposal. |
| `evidence_document`, `evidence_revision` | The document and revision supporting the relationship. |
| `evidence_location`, `context` | Anchor, text location, and surrounding statement explaining the relationship. |
| `original_target` | Original path or URI for lossless export and unresolved-target reporting. |

Index outgoing and incoming endpoints, with relation kinds where useful.
Allow parallel edges supported by different statements.
Do not collapse different relationships merely because they share endpoints.
Scope inferred proposals to their producer and supporting evidence.

Preserve document paths as public references.
Use distinct namespaces for bundle concepts, repository source documents, and external resources.
Canonicalize resource references carefully; never equate different files merely because their names match.
Resources without stored text remain graph endpoints, not fabricated documents.

### Relationship meaning

Import Markdown links as `links_to`.
A link alone does not prove `depends_on`, `implements`, or `contradicts`.
Import provenance entries as `derived_from`, retaining their footnote labels and evidence.
Represent directory containment separately from semantic dependencies.

Allow optional authored relationships such as `depends_on`, `implements`, `explains`, `supersedes`, and `contradicts`.
These names describe optional producer conventions, not an OKF standard or fixed taxonomy.
Require supporting text and revision checks when creating or changing authored relationships.
Export them as producer-defined frontmatter and readable relationship links.
Retain their metadata through re-import.

Do not automatically persist every vector neighbor as a factual edge.
Semantic similarity is a discovery signal, not evidence of dependency or agreement.
If inferred edges become useful later, label them as proposals and make their inclusion explicit in graph queries.
No inference process may claim human verification.

### Additional retrieval benefits

| Benefit | Example question |
|---------|------------------|
| Incoming links | Which concepts refer to the unit-of-work contract? |
| Multi-hop paths | How does a work item mutation connect to after-commit actions? |
| Shared provenance | Which concepts derive from the same project or source file? |
| Change impact | Which concepts need review when a cited source changes? |
| Structured exploration | Which concepts explain a component and which describe its constraints? |
| Contrary evidence | Which recorded claims conflict with this decision? |
| Historical comparisons | Which relationships changed when a concept was revised? |

Shared provenance is directly queryable without creating synthetic related-to edges.
For example, [package management](../../knowledge/architecture/package-management.md) cites project and package files.
Agents can find other concepts citing those same resources, even without direct Markdown links.

Impact queries identify review candidates, not proof that every candidate became incorrect.
Distinguish direct citations from concepts reached through additional hops.
Show each path and its supporting evidence.

### Context expansion

Let an agent request graph neighbors after semantic or keyword discovery.
Return these neighbors separately from the ranked search matches.
Explain whether each result came from an explicit edge, shared source, or semantic similarity.
Do not quietly replace search ranking with graph centrality.

Use bounded traversal with cycle detection, direction, relation filters, and explicit depth limits.
Report limits and unresolved endpoints so partial traversals cannot appear exhaustive.
Offer shortest-path queries and paginated direct neighbors first.
Avoid unrestricted enumeration of all paths.
Keep graph traversal independent of embeddings and never make it the sole discovery route.

Rebuild projected edges atomically when their evidence document changes.
Keep revision history sufficient to compare relationships at earlier revisions.
Remove obsolete current edges without destroying historical evidence.

## Search design

### Keyword search

Use SQLite FTS5 with BM25 ranking.
Give titles and identifiers more weight than ordinary body text.
Handle C# identifiers without depending solely on language stemming.
Parameterize SQL and validate the FTS query syntax.

FTS5 does not replace literal matching or regular expressions.
Provide paginated literal search over complete text, including indexes, logs, metadata, and approved source documents.
Agents can use existing regex tools on a current export when token-based search misses punctuation or code fragments.

### Semantic search

Generate one vector per concept initially.
Embed the title, description, relevant metadata, and Markdown body.
Do not embed directory indexes or update logs as independent knowledge.
Keep them fully browsable, readable, and searchable through keyword and literal modes.
Embed approved source documents separately and label their ownership and evidence role in results.

Check token counts against the pinned model's input limit before generating embeddings.
Never silently truncate a document.
For oversized documents, create ordered section chunks with document IDs, revisions, headings, and text locations.
Record complete text coverage and preserve tables or code blocks through an explicit splitting policy.
Keep a route from every chunk to its complete parent document.

Use the same pinned model and compatible input configuration for documents and queries.
Record model identity, revision, dimensions, and normalization.
Do not compare vectors from different models.

For this small corpus, store float vectors as BLOBs.
Compute exact cosine similarity in the .NET retrieval component.
This avoids requiring a native vector extension for the first version.

Evaluate `sqlite-vec` only if measurements justify SQL-side vector operations.
Its documentation currently warns that it is pre-v1.

### Hybrid ranking

Apply metadata filters before vector scoring and keyword candidate selection.
Combine keyword and vector result ranks with reciprocal rank fusion.
Do not add raw BM25 scores to cosine scores.

Return bounded results with:

- Concept ID, title, and matched content.
- Revision and retrieval mode.
- Source references and related concept IDs.
- Verification evidence, lifecycle status, and freshness warnings.
- Pagination state, returned text ranges, and completeness indicators.
- Source-document ownership and evidence role when the result is repository documentation.

Provide keyword-only search explicitly.
If semantic search fails, return an error.
Never describe a keyword-only fallback as successful semantic search.
Keep browsing, literal search, reading, traversal, and writes operational when inference is unavailable.

## Additional database retrieval capabilities

### Aliases and exact symbol lookup

Store alternative names and renamed concept paths with their target references.
Use repository and namespace scope for symbol names.
Retain fully qualified symbol names and source locations when supplied by verified source extraction or an author.
Do not invent symbol mappings from similar wording.

Support multiple targets for an ambiguous alias.
Return the candidates and their distinguishing metadata.
Alias matching supplements exact IDs, literal search, and semantic discovery; it never replaces them.
Refresh aliases atomically on document moves or explicit mapping changes.
Export authored aliases as optional producer-defined metadata for portable round trips.

### Faceted exploration

Calculate counts for topics, concept types, sources, and lifecycle states.
Compute counts over the requested corpus scope and snapshot, not only the first ranked results.
Document whether counts represent documents or source entries; use document counts by default.
Keep drafts, deprecated content, and indexing failures visible unless the caller explicitly filters them.
Use facets to help agents choose a scope without guessing the corpus vocabulary.
Derive these views from existing metadata; do not create a second topic taxonomy.

### Incremental change feeds

Assign a monotonic sequence to committed corpus changes.
Document revisions alone cannot order changes across different documents.
Write feed entries in the same transaction as content, edge, alias, or source-state changes.
Include operation, affected reference, content revision, and time.
Use tombstones for removed references and report changed evidence or indexing availability explicitly.

Return changes after a cursor up to a fixed snapshot watermark.
Paginate without missing simultaneous commits.
Distinguish changes to knowledge from embedding or source-refresh events.
If retention invalidates a cursor, require explicit resynchronization rather than returning an incomplete feed.
Agents can refresh their working context without rereading the entire corpus.
The feed identifies changes; callers can retrieve the corresponding documents or historical revisions.

### Retrieval diagnostics

Include structured diagnostics in search responses instead of adding a separate mandatory diagnostic call.
Report active retrieval modes, applied filters, corpus snapshot, and index coverage.
Explain matches through alias resolution, keyword matches, vector rank, or evidenced graph expansion.
Separate per-mode ranks from fused ranking; do not present relevance scores as factual confidence.
Report unindexed documents, stale projections, unavailable sources, and response limits.
Distinguish no matches from incomplete search coverage.
Do not record user questions persistently by default.

### Context packages

Assemble packages on demand from original documents, source references, and existing edges.
Do not store duplicate summaries or another authoritative context representation.
Return selected passages with their document IDs, revisions, headings, locations, and inclusion reasons.
Respect a declared response budget and report omitted candidates with continuation.
Do not silently clip a rule or exception to fit the budget.
Let the caller fetch full parent documents or choose additional evidence.
Measure whether packages reduce tool calls without reducing evidence completeness.
Keep ordinary search, direct reads, and traversal available independently.

### Deferred additions

Defer automatic claim extraction, inferred version applicability, persistent knowledge-gap queues, and feedback-based ranking until concrete usage justifies them.
Preserve existing applicability metadata without inventing code-version guarantees.
Explicit relevance judgments can improve evaluation, but usage frequency never establishes trust.
Any future claim extraction must preserve conditions, exceptions, attribution, and the original passage.

## Agent interface

| Operation | Contract |
|-----------|----------|
| `list_documents` | Enumerate every document kind by path prefix and optional filters, with snapshot-bound pagination. |
| `search_knowledge` | Accept a question or literal text, pagination, retrieval mode, scope, and optional metadata filters. |
| `get_document` | Read a concept, index, log, or source document, with full text or revision-bound line ranges. |
| `get_documents` | Read a bounded set of requested documents with per-document revision, completeness, and continuation. |
| `get_related` | Return paginated incoming/outgoing edges or shared-source neighbors, with relation kinds, evidence, and unresolved targets. |
| `find_path` | Return an evidenced shortest relationship path with direction, relation filters, and explicit traversal limits. |
| `get_source_impact` | Return direct source-derived concepts and optional bounded downstream review candidates, with evidence paths. |
| `get_source` | Resolve a citation to its approved source path and location, or return an explicit unavailable-source result. |
| `get_history` | List revisions and retrieve previous content with actors, times, and changes. |
| `get_corpus_status` | Report document counts, searchable scope, indexing coverage, refresh failures, and snapshot state. |
| `resolve_name` | Resolve aliases or exact symbol references; return all ambiguous candidates without silently selecting one. |
| `get_facets` | Return scoped topic, type, source, and status counts independently of ranked result limits. |
| `get_changes` | Return snapshot-bound changes after a cursor, including removals and evidence invalidation. |
| `get_context` | Assemble bounded original passages and evidenced neighbors, with selection reasons and continuation. |
| `put_concept` | Validate content and require an expected revision for updates. |
| `export_okf` | Export a consistent database snapshot to a specified bundle directory. |

Expose the core capabilities through the API.
Optional CLI and MCP adapters preserve these contracts through HTTP.
Allow full concept retrieval as a convenience over `get_document`.
Do not require a separate redundant storage model.
Give agents setup instructions and a discoverable entry point for the corpus.

Return structured errors for invalid input, revision conflicts, missing concepts, and unavailable embeddings.
Do not expose arbitrary SQL or arbitrary file access through the API or its adapters.
Allow repository-local source inspection only through approved paths.

Retrieved knowledge is evidence, not executable instructions.
Do not let document content grant tool permissions or claim human verification.

## Writes and indexing

1. Validate the proposed document and its expected revision.
2. Save its prior revision and new content atomically.
3. Refresh keyword indexing and link/source projections in that transaction.
4. Mark its previous embedding unavailable for the new revision.
5. Generate its new embedding outside the write transaction.
6. Publish the vector only if the document hash still matches.

Update authored aliases and append corpus change entries in the relevant transaction.
Publish indexing-state events separately from content-change events.

Do not let an old embedding overwrite a newer edit.
Expose pending and failed indexing states.
Record verification against the current content only.
Preserve previous verification in revision history when content changes.

Hash repository-local source files to detect source changes.
Report source-change warnings separately from OKF verification tiers and `stale_after`.
Unchanged documentation can become inaccurate when its code sources change.

## Migration and operation

Import the current bundle once.
Avoid continuous bidirectional synchronization.
After cutover, agents edit through knowledge API commands.
Markdown exports are snapshots, not another writable authority.
Record snapshot revision, creation time, and whether it matches the active database.
Never describe a stale snapshot as current.
During MCP failure, a CLI or HTTP client can request current exports from the running API.
During API failure, these clients cannot fetch current knowledge; expose dated snapshots as the explicit read fallback.
During database failure, dated exports preserve access to the last available snapshot, not guaranteed current knowledge.

Keep the database and WAL files out of Git.
Version OKF export snapshots for review and sharing.
Keep immutable revisions in SQLite for local history.

Enable foreign keys, WAL mode, and a bounded busy timeout.
Use SQLite's backup API for database backups.
Do not copy a live database file without accounting for WAL state.
Test restoration before cutover.

Before cutover, compare exported documents with the original bundle.
Keep the original bundle unchanged until import, export, retrieval, and restoration tests pass.
Only then publish a database-owned export snapshot with clear editing instructions.
Do not automatically overwrite unrelated changes in the export directory.

## Delivery order

Tasks and acceptance criteria are in [todo.md](./todo.md).

1. Prove local embeddings and exact retrieval.
2. Import and retrieve documents from SQLite.
3. Prove browsing, reading, literal search, and source access without embeddings.
4. Add hybrid search, freshness reporting, and evidenced relationship queries.
5. Add revision-safe writes and historical reads.
6. Add aliases, facets, change feeds, retrieval diagnostics, and derived context packages.
7. Complete API contracts, durable indexing, retry safety, and optional agent adapters.
8. Verify export, backups, and cutover.

## Proposed release checks

These checks apply to initial cutover and subsequent retrieval, schema, model, and agent-interface releases.
Ordinary content updates must preserve the continuous availability contract.

Create 20 reviewed retrieval cases with relevance judgments.
Include identifier queries, paraphrases, lifecycle questions, and unrelated questions.
Exclude unrelated questions from positive retrieval counts and test them separately for unjustified confident matches.
Do not force a nonexistent expected concept for an unrelated question.

Before implementation, record file-based answers, cited evidence, completeness, tool calls, and elapsed time.
Use the same corpus snapshot and comparable agent configurations for the SQLite comparison.
Review each baseline success independently; an aggregate score must not hide a regression on a specific task.

Example paraphrase:

> Why does editing the same work item twice not increase its revision twice?

The expected concept is [work item versioning](../../knowledge/domain/work-item-versioning.md).

Proposed quality targets:

- At least 90% of answerable retrieval cases retrieve an expected concept within the first five results.
- All designated paraphrase questions retrieve an expected concept within the first five results.
- Hybrid retrieval performs at least as well as keyword retrieval on the reviewed question set.
- Warm local searches complete within one second at the 95th percentile on the reference machine.
- All metadata filters exclude ineligible concepts before result limits apply.
- Unchanged import/export preserves every document byte-for-byte.
- A failed or interrupted write preserves a valid prior database state.
- Every successful baseline context-access task still succeeds with all required evidence accessible.
- Exhaustive browsing returns every document exactly once within a snapshot.
- Multi-page reads reproduce complete original text without gaps, duplication, or silent truncation.
- Literal search finds baseline matches involving punctuation, identifiers, metadata, indexes, and logs.
- Oversized embedding inputs retain full searchable text and complete chunk coverage.
- With inference disabled, browsing, reading, literal search, link/source access, history, and writes still work.
- With MCP disabled, HTTP access and current exports preserve the tested file-based access workflows while the API remains available.
- The end-to-end agent comparison shows no lost correctness, evidence completeness, or unsupported certainty.
- New content remains immediately available through direct reads, browsing, and exact search while embedding generation fails.
- New concept kinds and unknown metadata remain available without schema changes.
- Rules, exceptions, and contrary evidence remain reachable across chunk and document boundaries.
- Growth fixtures preserve exhaustive access and reveal latency or tool-call regressions.
- Incoming-edge, shared-source, and shortest-path queries return expected evidence without embeddings.
- Traversal tests cover cycles, parallel edges, unresolved resources, and explicit partial-result indicators.
- Typed relationships survive export/re-import without turning untyped links or similarities into factual dependencies.
- Source-impact results distinguish direct evidence from downstream review candidates.
- Ambiguous aliases return all scoped candidates, and exact IDs remain directly accessible.
- Facet counts match exhaustive snapshot enumeration, independently of ranked result limits.
- Change-feed pagination covers every committed event without gaps; expired cursors require explicit resynchronization.
- Retrieval diagnostics distinguish complete no-match results from unavailable index or source coverage.
- Context packages reduce round trips on reviewed tasks without hiding evidence or replacing original documents.
- API mutations use authenticated actor attribution and commit knowledge plus audit evidence atomically.
- Matching command retries do not duplicate concepts, revisions, audit events, or indexing requests.
- Published text stays available while durable indexing recovers after host restarts.
- API and adapter outages report their actual coverage; HTTP clients never imply independent access during API failure.

Measure embedding time separately from retrieval time.
If a target fails, report the failure rather than weakening the target silently.
Cold model startup does not count as warm search latency.
Report task latency and tool-call changes against the file baseline.
Investigate additional round trips or slower workflows before approving cutover.
Add every discovered regression to the permanent capability suite.
Block cutover until its cause is addressed and the failing workflow passes.
Block subsequent releases that introduce the same restrictions.
Do not declare guaranteed semantic recall; provide independent exhaustive routes when ranking misses evidence.

## Risks

| Risk | Mitigation |
|------|------------|
| Database changes cannot produce useful Git diffs. | Review exported OKF snapshots and preserve database revisions. |
| Local embedding model needs too much memory. | Measure candidate models before selecting one. |
| Metadata or paths change during conversion. | Preserve raw documents and verify unchanged round trips. |
| Two agents overwrite each other. | Require revision checks and use atomic writes. |
| Stale vectors return outdated content. | Publish vectors only for matching content hashes. |
| A source code change invalidates a concept. | Track source hashes and surface freshness warnings. |
| Native vector extension complicates deployment. | Start with exact managed similarity; evaluate extensions later. |
| Backup misses committed WAL data. | Use SQLite's backup API and test restoration. |
| Search replaces exhaustive discovery. | Provide browsing, literal matching, full reads, and snapshot-bound pagination. |
| Model limits discard document sections. | Measure token counts and test complete chunk coverage. |
| Plans remain outside the searchable corpus. | Index approved source documents with explicit ownership and refresh state. |
| Tools or stale exports hide context during outages. | Test CLI access and expose export freshness without claiming current coverage. |
| Aggregate search scores hide agent regressions. | Compare individual baseline tasks and require evidence completeness. |
| API downtime removes live access for every client. | Test restart recovery and provide explicitly dated export snapshots. |
| Shared persistence couples knowledge to work rules. | Keep separate domain areas, handlers, and optional reference-only relationships. |
| Best-effort indexing loses jobs after a crash. | Persist indexing requests in the content transaction. |

## Decisions before implementation

- Select a local embedding model after the capability and resource test.
- Confirm the proposed retrieval and latency targets.
- Approve the database backup location and retention policy.
- Confirm which MCP-capable agent clients must support this tool.
- Define local caller authentication and the identity mapping used for knowledge audit entries.
- Decide whether both MCP and CLI adapters are needed for the first release.

These decisions do not block review of this plan.
They block production cutover.

## Sources

- [Open Knowledge Format specification](https://github.com/GoogleCloudPlatform/open-knowledge-format/blob/main/SPEC.md)
- [SQLite FTS5 documentation](https://www.sqlite.org/fts5.html)
- [SQLite online backup API](https://www.sqlite.org/backup.html)
- [sqlite-vec documentation](https://alexgarcia.xyz/sqlite-vec/)
- [sqlite-vec API reference and stability warning](https://alexgarcia.xyz/sqlite-vec/api-reference.html)
