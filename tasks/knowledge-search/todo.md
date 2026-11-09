# Task List: SQLite Knowledge Corpus

See [plan.md](./plan.md) for storage ownership, design decisions, and release checks.
Do not change the existing domain task list.
All implementation paths below are proposed.

The capability preservation contract in [plan.md](./plan.md) is mandatory.
Record the file-based workflow baseline before implementation.
Do not approve cutover while any demonstrated context-access or agent-effectiveness regression remains unresolved.
Apply the continuous knowledge availability contract to future content, corpus growth, and every retrieval-system release.
Do not treat the initial corpus or migration benchmark as the complete definition of agent capability.

## Task 1: Prove local semantic retrieval

**Description:** Test a local embedding model on the current corpus before building the storage system.
Use the existing infrastructure and application test structure for the local inference experiment.

**Acceptance criteria:**
- [ ] Generate document and query embeddings without sending content outside the machine.
- [ ] Record model identity, dimensions, memory usage, and measured embedding latency.
- [ ] The versioning paraphrase retrieves the expected concept within five results; oversized inputs fail explicitly or use complete chunks.

**Verification:** Run focused embedding and similarity tests.
Compare similarity against known vectors.
Keep temporary embedding outputs outside the repository.

**Dependencies:** None.

**Estimated scope:** Medium; local embedding integration, similarity tests, and a small retrieval fixture.

## Task 2: Import the corpus into SQLite

**Description:** Create the schema and transactional OKF importer.
Add an application query and API endpoint that retrieve a concept by its public reference.

**Acceptance criteria:**
- [ ] Import every current document, including indexes and logs, with its original path and text.
- [ ] Preserve optional and unknown metadata, provenance, and unresolved link targets.
- [ ] Malformed input rolls back the import and returns an explicit error; repeated identical imports do not create duplicates.

**Verification:** Run focused importer, retrieval, and schema tests.
Compare source and imported document counts, text hashes, and link targets.

**Dependencies:** Task 1.

**Estimated scope:** Medium; schema migration, importer, API retrieval slice, and focused tests.

## Checkpoint: Storage foundation

- [ ] Local embedding inference works on the target machine.
- [ ] Import preserves the current corpus without changing its source files.
- [ ] The integrated layers build and focused tests pass.

## Task 2A: Preserve file-based context access

**Description:** Add exhaustive browsing, complete reads, literal search, relationship traversal, and source access through application queries and HTTP.
Index approved repository plans and documentation as read-only source projections.

**Acceptance criteria:**
- [ ] Snapshot-bound enumeration and range reads cover every document kind without gaps, duplicates, or hidden truncation.
- [ ] Literal search and link/source access preserve baseline matches and evidence; inference remains disabled throughout these tests.
- [ ] Approved plans and documentation remain file-owned, searchable, and distinguishable from concepts, with explicit refresh warnings.

**Verification:** Replay file-based context-access cases against the imported snapshot.
Include indexes, logs, punctuation, anchors, missing sources, and the existing domain plan.
Verify regex workflows through a temporary current export.

**Dependencies:** Task 2.

**Estimated scope:** Medium; browsing/read operations, source projections, exact search, and capability tests.

## Task 3: Deliver hybrid search

**Description:** Add FTS5, stored vectors, filtered ranking, and source freshness reporting.

**Acceptance criteria:**
- [ ] Keyword, semantic, and hybrid modes return paginated, cited results with deterministic tie-breaking and explicit content completeness.
- [ ] Apply filters before candidate limits; distinguish OKF trust, lifecycle, expiry, and source-change warnings.
- [ ] Meet the proposed retrieval targets; report pending embeddings or inference failures explicitly.

**Verification:** Run the reviewed 20-case retrieval suite, including separate unrelated-question checks.
Measure warm query embedding and database retrieval latency separately.
Test negative queries, identifier queries, and selective filters.
Test complete chunk coverage for oversized documents.
Compare each successful file-based task, not only aggregate retrieval scores.

**Dependencies:** Task 1 and Task 2A.

**Estimated scope:** Medium; indexing, search, freshness checks, and focused tests.

## Task 3A: Deliver evidenced relationship retrieval

**Description:** Extend link projections into indexed edges.
Add incoming links, shared-source discovery, shortest paths, and bounded source-impact queries.

**Acceptance criteria:**
- [ ] Preserve relation kind, origin, evidence revision, context, and unresolved endpoints; allow distinct parallel edges.
- [ ] Graph queries work without embeddings and expose direction, traversal limits, and supporting evidence.
- [ ] Optional authored relationships survive OKF round trips; semantic similarity never becomes an asserted dependency automatically.

**Verification:** Run fixtures for reverse links, shared sources, paths, cycles, parallel edges, document moves, and source-impact candidates.
Compare relationship evidence before and after revision changes and export/re-import.
Verify the package-management concept can discover other concepts sharing its cited resource.

**Dependencies:** Task 2A.

**Estimated scope:** Medium; edge projection, graph query operations, relationship metadata handling, and focused tests.

## Task 4: Add revision-safe knowledge writes

**Description:** Support validated concept creation and updates through knowledge domain operations, application commands, and HTTP endpoints.
Update revisions, keyword indexes, provenance, and links atomically.

**Acceptance criteria:**
- [ ] Reject conflicting revisions; expose historical reads and preserve old-ID access after document moves.
- [ ] Never publish an embedding for outdated content; expose pending and failed indexing states.
- [ ] Preserve unknown metadata and do not carry old verification forward as confirmation of changed content.
- [ ] Knowledge changes and knowledge-specific audit events commit atomically without requiring work records or approval.

**Verification:** Run concurrent update, transaction rollback, interrupted indexing, and metadata-preservation tests.
Run historical retrieval and document-move tests with incoming links and relative source paths.
Verify writes succeed without a running embedding model.
Verify changed evidence refreshes current edge projections and preserves historical relationship context.

**Dependencies:** Task 3 and Task 3A.

**Estimated scope:** Medium; write operations, revision handling, embedding publication, and tests.

## Checkpoint: Retrieval and editing

- [ ] The search quality and latency reports meet the reviewed targets.
- [ ] Two concurrent edits cannot silently overwrite each other.
- [ ] Failed inference cannot appear as successful semantic search.
- [ ] Every tested file-based access workflow still succeeds without embeddings.

## Task 4A: Add aliases and faceted discovery

**Description:** Add scoped aliases, exact symbol references, and metadata facets through application queries and HTTP.

**Acceptance criteria:**
- [ ] Alias resolution reports ambiguous candidates and preserves direct-ID access without invented symbol mappings.
- [ ] Facets count documents across the requested scope and snapshot, independently of top-ranked results.
- [ ] Authored aliases survive export/re-import, and moves refresh mappings atomically.

**Verification:** Test ambiguous names, qualified symbols, renamed paths, filtered facet counts, and alias round trips.

**Dependencies:** Task 4.

**Estimated scope:** Medium; alias storage/resolution, facet queries, write integration, and focused tests.

## Task 4B: Add incremental change retrieval

**Description:** Publish transactional corpus changes through a paginated cursor-based feed.

**Acceptance criteria:**
- [ ] Changes receive monotonic sequence numbers in their committing transaction, including removals and evidence invalidation.
- [ ] Snapshot-bound pagination preserves all events during concurrent writes; expired cursors require explicit resynchronization.
- [ ] Content changes remain distinguishable from indexing and source-refresh events.

**Verification:** Test concurrent writes, rollback, pagination boundaries, removed references, expired cursors, and restored backups.

**Dependencies:** Task 4A.

**Estimated scope:** Medium; change schema, transactional publication, feed queries, and focused tests.

## Task 4C: Explain retrieval and assemble context

**Description:** Add structured retrieval diagnostics and on-demand context packages using existing documents and edges.

**Acceptance criteria:**
- [ ] Responses explain active modes, filters, matching reasons, snapshot, limits, and unavailable coverage without treating relevance as truth.
- [ ] Packages retain original passages, evidence locations, revisions, selection reasons, and explicit continuation for omitted material.
- [ ] Packages improve reviewed tool-call counts without reducing evidence completeness; independent reads and search remain available.

**Verification:** Test partial indexes, no-match results, ambiguous aliases, graph expansion, budgets, and rule/exception boundaries.
Compare packaged and independent-read workflows on the same evidence snapshot.

**Dependencies:** Task 4A.

**Estimated scope:** Medium; search diagnostics, context assembly, API queries, and focused tests.

## Task 4D: Make indexing durable

**Description:** Persist revision-bound embedding jobs in the knowledge write transaction.
Run inference outside that transaction and recover jobs after restart.

**Acceptance criteria:**
- [ ] Committed writes retain pending jobs after host failure; rolled-back writes create no jobs.
- [ ] Claims, bounded retries, and terminal failures remain visible; stale jobs cannot overwrite newer vectors.
- [ ] Knowledge publication and non-semantic retrieval remain independent of embedding completion.

**Verification:** Test interrupted jobs, restart recovery, concurrent claims, transaction rollback, and revision races.

**Dependencies:** Task 4.

**Estimated scope:** Medium; durable job schema, worker, publication handling, and integration tests.

## Task 5: Complete API identity and retry contracts

**Description:** Standardize knowledge HTTP contracts and authenticate caller attribution.
Add idempotency for retryable creation and import operations.

**Acceptance criteria:**
- [ ] OpenAPI describes retrieval, writes, citations, completeness, ETags, and consistent Problem Details errors.
- [ ] Actor attribution comes from the selected caller identity mechanism, not an untrusted payload.
- [ ] Matching retries replay one committed result; conflicting keys or stale revisions fail explicitly without duplicate effects.

**Verification:** Test authenticated search/read/update flows, stale ETags, simultaneous retries, payload conflicts, and rollback.
Compare agent answer correctness and evidence completeness against the recorded file baseline.

**Dependencies:** Task 4B, Task 4C, and Task 4D.

**Estimated scope:** Medium; identity wiring, HTTP contract conventions, idempotency handling, and integration tests.

## Task 5A: Connect approved agent clients

**Description:** Implement only the approved thin MCP or CLI adapters over HTTP.
Do not give agents database access.

**Acceptance criteria:**
- [ ] Approved clients expose the API capabilities without duplicating application policies.
- [ ] Adapter failures leave HTTP access available; API failures explicitly limit access to dated export snapshots.
- [ ] Agent setup and outage instructions explain authentication, discovery, completeness, and fallback freshness.

**Verification:** Test an agent retrieval/write flow and both adapter-only and API-host outages.
Verify no adapter opens SQLite or claims live coverage from a stale snapshot.

**Dependencies:** Task 5.

**Estimated scope:** Medium; approved adapter, client configuration, documentation, and contract tests.

## Task 6: Verify export, restoration, and cutover

**Description:** Export consistent OKF snapshots and back up the database safely.
Switch editing authority only after restoration and conformance checks pass.

**Acceptance criteria:**
- [ ] Unchanged exports preserve document bytes and paths; edited exports remain OKF-conformant with valid metadata.
- [ ] A SQLite backup restores documents, revisions, links, and search results after a simulated loss.
- [ ] Publish editing, discovery, backup, and outage instructions; expose export freshness and retain the original bundle until approval.

**Verification:** Run import/export round-trip, OKF conformance, link-resolution, and backup restoration tests.
Verify export conflict detection before replacing any existing snapshot.
Replay the capability suite after restoration and test an outdated snapshot warning.

**Dependencies:** Task 5A.

**Estimated scope:** Medium; exporter, backup operation, maintenance documentation, and integration tests.

## Checkpoint: Ready for cutover

- [ ] The user approved the local model, release targets, backup policy, and agent clients.
- [ ] All retrieval, editing, export, and restoration checks pass.
- [ ] No baseline context-access or agent-effectiveness regression remains unresolved.
- [ ] Tests cover inference outages, MCP outages, oversized documents, and snapshot pagination.
- [ ] The existing domain plan and task list remain unchanged.
- [ ] The user approved SQLite as the active editing authority.
- [ ] Knowledge remains separate from work management, with optional references and no imposed approval workflow.
- [ ] Shared transactions preserve audit consistency and durable indexing requests.

## Continuing verification

Run relevant capability tests after storage, retrieval, model, or agent-interface changes.
Add newly discovered knowledge-access failures to the permanent suite.

- [ ] New documents remain immediately accessible while embedding generation is pending or failed.
- [ ] Unfamiliar concept kinds, unknown metadata, and long documents retain complete content access.
- [ ] Agents can choose browsing, literal search, semantics, or traversal without a mandatory retrieval sequence.
- [ ] Batch reads and continuation preserve rules, exceptions, related evidence, and historical context.
- [ ] Corpus growth and ranking changes do not remove exhaustive discovery or hide indexing gaps.
- [ ] Status responses distinguish available knowledge from the subset covered by semantic indexes.
- [ ] Graph changes preserve relationship evidence and do not confuse similarity, containment, or citations with factual dependency.
- [ ] Aliases, facets, change cursors, and context packages remain correct across writes, moves, and restoration.
- [ ] Diagnostics report incomplete coverage; retrieval scores and usage counts never imply factual trust.
- [ ] Subsequent releases cannot bypass unresolved corpus-effectiveness regressions merely because migration previously passed.
