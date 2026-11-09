# Knowledge API

The local API exposes the SQLite knowledge corpus at `/api/knowledge`.
Requests must pass the local API boundary and use an allowed client identity.

## Import and read

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/imports` | Read the configured local knowledge bundle and approved Markdown projections. |
| `GET /api/knowledge/documents` | Browse documents with snapshot-bound continuation tokens. |
| `GET /api/knowledge/documents/by-reference` | Read a document or a revision-bound line range. |
| `GET /api/knowledge/documents/by-reference/revisions` | List stored revisions for a document. |

The document read endpoint accepts `reference`, `revision`, `firstLine`, and `lastLine`.
It returns an `ETag` that contains the selected revision.
The response marks whether the returned Markdown is complete.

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
| `POST /api/knowledge/relationships/path` | Find a shortest evidence-bound path with a bounded depth. |
| `POST /api/knowledge/relationships/shared-sources` | Find other concepts that cite the same source. |

The relationship query accepts `reference`, `direction`, `relation`, `pageSize`, and `continuationToken`.
The path query accepts `fromReference`, `toReference`, `direction`, `relation`, and `maxDepth`.
The shared-source query accepts `reference`, `pageSize`, and `continuationToken`.
Relationship responses preserve the supporting evidence reference and revision.

## Local indexing

The API uses the local Ollama endpoint by default.
Set `Cylon:Knowledge:EmbeddingEndpoint` and `Cylon:Knowledge:EmbeddingModel` to change the loopback endpoint or model.
The embedding provider rejects non-loopback HTTP endpoints.
Set `Cylon:Knowledge:EnableEmbeddingWorker` to `false` to disable background indexing.

The worker claims revision-bound SQLite jobs and retries failures at most three times.
A successful job stores the model tag, vector dimensions, and vector in the same transaction that marks the current document indexed.
A stale job cannot publish a vector for newer document content.
Import and non-semantic retrieval remain available when the model is unavailable.

## Current limits

Knowledge concepts and approved Markdown source projections are searchable.
Source-code references remain links to repository files, not copied source documents.
Semantic retrieval uses document-level vectors and does not split oversized content into chunks.
Knowledge write and move endpoints are not implemented.
