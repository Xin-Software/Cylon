# Knowledge API

The local API exposes the SQLite knowledge corpus at `/api/knowledge`.
The canonical OpenAPI document is available at `/openapi/v1.json`.
It describes operation purpose, request and response schemas, query parameters, and ProblemDetails errors.
Every unsafe `/api` request must include exactly one `Origin` header that matches the API scheme, host, and effective port.
Missing Origin returns `400 same_origin_required`.
Duplicate, malformed, or nonmatching Origin returns `400 cross_origin_request`.
Send JSON content on every POST, PUT, PATCH, or DELETE request.
Audited import and concept writes require a root `attribution` object.
The object requires `kind` with the value `human` or `agent`.
It accepts an optional nonblank `label`.
The claim records caller-supplied attribution and does not authenticate the caller.
These writes do not require `X-Cylon-Client` or a configured actor.
Query-only POST requests do not require attribution or `X-Cylon-Client`.

## Import and read

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/imports` | Read the configured local knowledge bundle and approved Markdown projections. |
| `GET /api/knowledge/documents` | Browse documents with snapshot-bound continuation tokens. |
| `GET /api/knowledge/documents/by-reference` | Read a document or a revision-bound line range. |
| `GET /api/knowledge/documents/by-reference/revisions` | List stored revisions for a document. |

The document read endpoint accepts `reference`, `revision`, `firstLine`, and `lastLine`.
`reference` is required.
`revision`, `firstLine`, `lastLine`, and `continuationToken` are optional.
The document list endpoint accepts optional `pathPrefix`, `pageSize`, and `continuationToken` query parameters.
`pageSize` defaults to 50.
The revision list endpoint requires the `reference` query parameter.
Each revision includes `attribution` with its persisted caller claim and preserves the historical `actor` value.
Unavailable historical claims use `kind: "unknown"`, `label: null`, and `source: "legacy"`.
Schema version 10 adds an audit lookup index for revision attribution without changing historical rows.
`GET /api/knowledge/documents/by-reference` returns an `ETag` for the selected revision.
The revision-list endpoint does not return this ETag.
The response marks whether the returned Markdown is complete.
Range responses include a continuation token bound to the document ID and revision.
Pass `continuationToken` to read the next range from the same revision.

## Search and relationships

`POST /api/knowledge/search` accepts a `SearchKnowledgeQuery` JSON body.
The import endpoint requires a JSON object with caller attribution and accepts an optional `confirm` field.
The current import handler does not use the `confirm` value.
Send the matching API `Origin` on every import, search, and relationship POST request.
These query-only POST requests do not require the legacy client label.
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
The shared-source query accepts `reference`, `pageSize`, and `continuationToken`.
Relationship responses preserve the supporting evidence reference and revision.
Anchor-only Markdown links resolve to the current document and retain their anchors.
Relationship-history pages include the archive time and use snapshot-bound continuation tokens.
Source-impact queries accept a source reference and `maxDepth` from zero to eight.
Source-impact responses separate direct evidence from downstream candidates and include each candidate's evidence path.
They report partial results when traversal reaches its 500-result bound.

## Concept writes

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/concepts` | Create a concept with its metadata and lifecycle. |
| `PUT /api/knowledge/concepts/{id}` | Update a concept at the expected revision. |
| `POST /api/knowledge/concepts/{id}/move` | Move a concept and preserve its old reference as an alias. |

Updates and moves require one quoted positive revision in `If-Match`.
Successful writes return the new revision in `ETag`.
The API rejects stale revisions with `412 Precondition Failed`.
Create, update, and move request bodies include root caller attribution.
Writes store document revisions, change-feed entries, indexing requests, and audit events in one SQLite transaction.
Each changed imported document creates an audit event; identical imports create no event.
An audit failure rolls back the import.
They do not require a work item or an available embedding model.
Changed Markdown removes its top-level `verified` metadata value.
Updates retain metadata keys that the request omits.
Moves keep prior references readable and update current relationship projections.
Later bundle imports ignore old paths that resolve through move aliases.
Changed links to an old path resolve to the current document reference.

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
The embedding request disables truncation, so oversized input fails instead of producing a partial-content vector.
Source-impact traversal uses explicit graph edges and does not infer dependencies from similarity.
