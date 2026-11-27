# Knowledge API

The local API exposes the SQLite knowledge corpus at `/api/knowledge`.
The canonical OpenAPI document is available at `/openapi/v1.json`.
It describes operation purpose, request and response schemas, query parameters, and ProblemDetails errors.
Every unsafe API request requires one matching `Origin` header and JSON content.
Mutation requests also require a root `attribution` object with `kind` set to `human` or `agent`.
Attribution claims are unverified and do not authenticate callers.
Query-only POST requests require `Origin` but do not require attribution.

## Select a workspace

Run `cylon workspace` in a worktree on an initialized branch.
Send the returned UUID in one `X-Cylon-Workspace` header on every `/api/knowledge` request.
For the central host, also send one `X-Cylon-Project` header with the project's UUID.
Use `cylon project current` to find this UUID.
Use `GET /api/workspaces` with the project header to list its initialized branches.
The central host serves workspace requests independently of the current Git checkout.

| HTTP status | Code | Action |
|---|---|---|
| 400 | `invalid_workspace` | Send one valid workspace ID. |
| 404 | `unknown_workspace` | Check the project and workspace IDs. |

Legacy repository-local installations use `GET /api/workspaces/main` for the browser and check the checkout branch during requests.
Follow the running OpenAPI contract for legacy cutover and branch errors.

See the [repository guide](repository-local-use.md#knowledge-workspaces) for hooks, migration, fork resolution, and recovery.

## Browse and read

| Method and path | Purpose |
|---|---|
| `GET /api/knowledge/documents` | Browse documents with optional exact source-path and tag filters. |
| `GET /api/knowledge/reviews/queue` | Browse concepts ordered by review priority and review date. |
| `GET /api/knowledge/documents/by-reference` | Read a document or a revision-bound line range. |
| `GET /api/knowledge/documents/by-reference/revisions` | List stored revisions for a document. |

Knowledge bundle import and export routes do not exist.
Concept writes do not project Markdown links, footnotes, or nested paths into relationship edges.
Concept creation can store caller-supplied relationship edges.
Existing graph edges remain available through the relationship read endpoints.

The document read endpoint accepts `reference`, `revision`, `firstLine`, and `lastLine`.
`reference` is required.
`revision`, `firstLine`, `lastLine`, and `continuationToken` are optional.
The document list endpoint accepts optional `pathPrefix`, `sourcePath`, `tag`, `pageSize`, and `continuationToken` query parameters.
`sourcePath` matches the source resource exactly, and `tag` matches the tag exactly.
The API combines supplied filters and applies them in SQLite before paging.
Direct source-path lookup reads source-link tables and does not traverse relationship edges.
`pageSize` defaults to 50.
The revision list endpoint requires the `reference` query parameter.
`GET /api/knowledge/documents/by-reference` returns an `ETag` for the selected revision.
The revision-list endpoint does not return this ETag.
The response marks whether the returned Markdown is complete.
Range responses include a continuation token bound to the document ID and revision.
Pass `continuationToken` to read the next range from the same revision.

## Search and relationships

`POST /api/knowledge/search` accepts a `SearchKnowledgeQuery` JSON body.
`literal` mode searches exact text without embedding inference.
`keyword` mode uses SQLite FTS5 and BM25 without embedding inference.
`semantic` and `hybrid` modes use the configured local embedding model.
Semantic model failures return errors and never fall back to keyword-only results.

Search responses include result revisions, cited sources, retrieval scores, document completeness, and coverage warnings.
Use the returned search continuation token for later pages.
The token binds the search query to the corpus snapshot and expires when that snapshot changes.
Scores show retrieval order, not factual confidence.
Agents can use browsing, literal search, or relationship queries when semantic indexing is incomplete.

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/relationships/query` | Read incoming, outgoing, or bidirectional edges. |
| `POST /api/knowledge/relationships/history` | Read archived relationship evidence by endpoint and direction. |
| `POST /api/knowledge/relationships/source-impact` | Find direct source evidence and bounded downstream review candidates. |
| `POST /api/knowledge/relationships/path` | Find a shortest evidence-bound path with a bounded depth. |
| `POST /api/knowledge/relationships/shared-sources` | Find other concepts that cite the same source. |

The relationship query accepts `reference`, `direction`, `relation`, `pageSize`, and `continuationToken`.
The path query accepts `fromReference`, `toReference`, `direction`, `relation`, and `maxDepth`.
Path traversal accepts a maximum depth from one through eight.
Path traversal orders neighbors with .NET ordinal comparison and selects equal-neighbor evidence with `Guid.CompareTo`.
The response reports incomplete results when a traversal limit truncates its search.
The shared-source query accepts `reference`, `pageSize`, and `continuationToken`.
It finds shared resources through source-link tables, not `derived_from` edges.
Results include source and related references, the related document revision, and its citation ID and title.
The legacy `context` field is empty because source-link records do not contain graph context.
Relationship responses preserve the supporting evidence reference and revision.
Relationship-history pages include the archive time and use snapshot-bound continuation tokens.
Source-impact queries accept a namespaced source reference and `maxDepth` from zero to eight.
The API reads `directEvidence` from source-link tables.
Each direct evidence item includes the concept reference, revision, and source link.
Downstream candidates follow explicit relationship edges and include each candidate's graph evidence path.
Source-impact does not use `derived_from` edges for direct evidence or traversal.
The API reports partial results when direct evidence or downstream candidates exceed 500 items.

## Concept review history

| Method and path | Purpose |
|---|---|
| `GET /api/knowledge/reviews/queue` | List concepts for periodic review. |
| `POST /api/knowledge/concepts/{id}/reviews` | Record an immutable review for the current concept revision. |

The review queue accepts `pageSize` and `continuationToken` query parameters.
`pageSize` defaults to 50 and accepts values from one through 200.
Never-reviewed concepts appear first.
Outdated revisions and unresolved reviews follow, ordered before current reviews.
The queue uses review time, binary reference order, and document ID as stable tie-breakers.
The continuation token binds the page size and corpus snapshot.
Review writes change the browse snapshot but do not change the content snapshot.
The queue returns the latest review time, revision, outcome, summary, and findings for each concept.
It also reports whether the latest review covers the current content revision.

The review write accepts `outcome`, `summary`, `findings`, and root caller `attribution`.
Outcomes are `accurate`, `updated`, and `needsFollowUp`.
Each finding contains `claim`, `assessment`, and `evidence` text.
Assessments are producer-supplied text and are not validated as factual conclusions.
The write requires the current quoted content revision in `If-Match`.
Stale revisions return `412 Precondition Failed` with code `stale_knowledge_revision`.
Each successful write adds an immutable review record and a browse change sequence.
The record stores the reviewed revision, UTC time, outcome, summary, findings, and caller attribution.
The write does not change document content, content revision, `UpdatedAt`, or content hash.
The response returns the persisted review and keeps the same content revision in `ETag`.
Every review adds a history row, including reviews with no findings.

## Concept writes

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/concepts` | Create a concept with typed fields, body Markdown, optional relationships, and caller attribution. |
| `PUT /api/knowledge/concepts/{id}` | Update a concept with caller attribution at the expected revision. |
| `POST /api/knowledge/concepts/{id}/move` | Move a concept with caller attribution and preserve its old alias. |
| `POST /api/knowledge/concepts/{id}/relationships` | Add an explicit relationship to an existing concept. |
| `DELETE /api/knowledge/concepts/{id}/relationships` | Remove a relationship by target ID and relation. |

Updates and moves require one quoted positive revision in `If-Match`.
Successful writes return the new revision in `ETag`.
The API rejects stale revisions with `412 Precondition Failed`.
Create and update requests provide `markdown`, `title`, `description`, `type`, `tags`, `sources`, and `attribution`.
Create requests may also provide `relationships` as `{targetId, relation}` pairs.
Each target ID must identify an existing concept, and each relation must contain non-whitespace text.
The API rejects unknown targets, self-links, duplicate pairs, and malformed entries with `400 Bad Request`.
The create operation stores the concept and its edges atomically at concept revision one.
Created edges use the `AuthoredAssertion` origin and remain available through graph query, history, and path endpoints.
Markdown contains the body only; the API does not parse frontmatter.
Each update replaces the title, description, type, tags, and source links.
Each source link has a resource and optional citation ID and title.
Writes store document revisions, typed field snapshots, change-feed entries, and indexing requests in one SQLite transaction.
The transaction also queues a content-addressed event and updates document heads.
They do not require a work item or an available embedding model.
Moves keep prior references readable and update references on existing graph edges.
Concept updates do not change relationship edges.
No concept write creates relationship edges from Markdown, footnotes, or repository paths.

Both relationship mutations require caller attribution and the current quoted source revision in `If-Match`.
The add request body contains `targetId`, `relation`, and `attribution`.
The remove request uses `targetId` and `relation` query parameters with attribution in its JSON body.
Adding returns `201 Created`; removing returns `204 No Content`.
Both responses include the new source revision in `ETag`.
Adding returns the persisted edge in the graph query shape.
The edge includes its stored ID, endpoint references, relation, origin, and evidence revision.
Its evidence revision is the new source revision in `ETag`.
Missing `If-Match` returns `428 Precondition Required`.
Stale revisions return `412` with code `stale_knowledge_revision`.
Invalid or self-links return `400`; missing concepts or edges return `404`; duplicate edges return `409`.
Each successful edge mutation increments only the source concept revision.
The API stores the edge change, history snapshot, revision, change record, and indexing job in one transaction.
Each mutation refreshes keyword indexing and queues embeddings for the new source revision.
The target concept revision remains unchanged.
Concept PUT does not change relationships.

The one-time migration from schema version 12 to 13 drops and recreates the Knowledge tables.
It deletes existing Knowledge data and does not backfill metadata or frontmatter.
Back up the database before the first startup that applies this migration.
Plans, work items, and other non-Knowledge data remain intact.
The migration from schema version 13 to 14 adds the review table without rebuilding existing Knowledge tables.

## Local indexing

The API uses the local Ollama endpoint by default.
Set `Cylon:Knowledge:EmbeddingEndpoint` and `Cylon:Knowledge:EmbeddingModel` to change the loopback endpoint or model.
The embedding provider rejects non-loopback HTTP endpoints.
Set `Cylon:Knowledge:EnableEmbeddingWorker` to `false` to disable background indexing.

The worker processes registered workspaces separately.
It claims revision-bound SQLite jobs and retries failures at most three times.
A successful job stores the model tag, vector dimensions, and vector in the same transaction that marks the current document indexed.
A stale job cannot publish a vector for newer document content.
Non-semantic retrieval remains available when the model is unavailable.

## Central workspace synchronization

The local client reads committed event files from Git.
It sends those files to `POST /api/knowledge/sync` with project and workspace headers.
The response includes retained events, conflicted document IDs, repository source paths, and an event snapshot token.
The client writes missing events into `knowledge-events/` without creating a Git commit.
The host retains divergent histories and rejects edits to conflicted documents.
Use `POST /api/knowledge/sync/resolve` with `chosenLeaf` to select a conflicting version.
The resolution joins all current leaves of that document.
The client reads the requested source paths from the same committed Git tree.
After export, it sends the snapshot token, source states, and contents to `POST /api/knowledge/sync/complete`.
The host rebuilds the source search documents from this snapshot.
If concurrent edits change the events, the host rejects completion and preserves the previous freshness time.
Run `cylon workspace` again to export the new events.
All synchronization operations require caller attribution.

`GET /api/workspaces` returns `lastSynchronizedAt` for each initialized branch workspace.
It returns null until the host records a successful completion.

## Current limits

Workspace search includes concepts and local projections of referenced, committed UTF-8 files.
Missing, binary, or unavailable sources have diagnostic states.
The local client reads Git blobs without following symbolic links.
Semantic retrieval uses document-level vectors and does not split oversized content into chunks.
The embedding request disables truncation, so oversized input fails instead of producing a partial-content vector.
Source-impact traversal uses explicit graph edges and does not infer dependencies from similarity.
