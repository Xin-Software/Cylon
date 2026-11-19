# Knowledge API

The local API exposes the SQLite knowledge corpus at `/api/knowledge`.
The canonical OpenAPI document is available at `/openapi/v1.json`.
It describes operation purpose, request and response schemas, query parameters, and ProblemDetails errors.
Every unsafe API request requires one matching `Origin` header and JSON content.
Mutation requests also require a root `attribution` object with `kind` set to `human` or `agent`.
Attribution claims are unverified and do not authenticate callers.
Query-only POST requests require `Origin` but do not require attribution.

## Import and read

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/imports` | Capture submitted Markdown and return a durable preview. |
| `GET /api/knowledge/imports/{submissionId}` | Read the durable preview, status, and committed outcome. |
| `POST /api/knowledge/imports/{submissionId}/apply` | Apply the exact captured preview with caller attribution. |
| `GET /api/knowledge/documents` | Browse documents with snapshot-bound continuation tokens. |
| `GET /api/knowledge/documents/by-reference` | Read a document or a revision-bound line range. |
| `GET /api/knowledge/documents/by-reference/revisions` | List stored revisions for a document. |

The document read endpoint accepts `reference`, `revision`, `firstLine`, and `lastLine`.
`reference` is required.
`revision`, `firstLine`, `lastLine`, and `continuationToken` are optional.
The document list endpoint accepts optional `pathPrefix`, `pageSize`, and `continuationToken` query parameters.
`pageSize` defaults to 50.
The revision list endpoint requires the `reference` query parameter.
`GET /api/knowledge/documents/by-reference` returns an `ETag` for the selected revision.
The revision-list endpoint does not return this ETag.
The response marks whether the returned Markdown is complete.
Range responses include a continuation token bound to the document ID and revision.
Pass `continuationToken` to read the next range from the same revision.

### Submit, inspect, and apply

The configured-directory import operation no longer exists.
Legacy `{}` and `{"confirm":true}` submissions return 400 without corpus changes.
The replacement accepts this shape:

```json
{
  "submissionId": "f67513f6-cf24-4434-b679-3b728982663d",
  "bundleRoot": "knowledge",
  "documents": [
    {
      "path": "guidelines/validation.md",
      "content": "---\ntype: Guideline\ntitle: Validation\n---\n# Validation\nReject invalid input.\n"
    }
  ],
  "attribution": {"kind":"agent","label":"knowledge import"}
}
```

Generate one submission ID for each intended import.
Reuse that ID and the same input after an uncertain submission response.
The endpoint returns 201 and a `Location` status URL, including on identical retries.
Reusing an ID with different canonical input returns 409.
IDs and compact outcomes survive API restarts indefinitely.

`bundleRoot` identifies a repository-relative virtual directory.
Each document path identifies a Markdown file relative to that directory.
The server reads only submitted content.
It never reads neighboring files, copies source documents, changes original files, or fetches URLs.
External URLs and unresolved repository references remain evidence.
References that escape the virtual repository cause validation errors.
Bundle-rooted Markdown links, such as `/conventions/testing.md`, remain inside the declared bundle.
Relative links can identify source references outside the bundle but inside the repository.

The parser preserves exact Markdown, structured YAML, unknown metadata, anchors, original targets, and evidence locations.
Concept, index, and log references retain their existing namespaces.
Imported verification metadata records an existing claim, not a new verification.
Markdown links remain `links_to` relationships rather than semantic assertions.

The fingerprint starts with `v1:` and contains a lowercase SHA-256 digest.
Its input starts with `cylon-knowledge-bundle-v1` and the normalized root.
The root normalization removes trailing slashes.
The encoding then includes each ordinal-sorted path and its exact content.
Each string uses UTF-8 with an eight-byte, big-endian byte-length prefix.
Whitespace and line-ending changes therefore change the fingerprint.

The preview contains `submissionId`, `fingerprint`, `bundleRoot`, `status`, `createdAt`, `expiresAt`, `documents`, `warnings`, and `outcome`.
Document dispositions are `new`, `identical`, `conflict`, or `ignored_alias`.
Invalid submissions return ProblemDetails instead of a partial preview.
Warnings identify unresolved targets and their original targets and locations.
Unresolved references alone do not block application.
Moved documents keep their aliases, so submitted old paths cannot overwrite their current records.
A differing record at a current reference blocks the entire apply.

Compare Markdown exactly, including whitespace and line endings.
Structured metadata comparisons ignore object-key order.
Document kind, concept type, lifecycle, and projected relationships also participate in equality.
Relationship equality includes source, canonical target, relation, origin, location, context, anchor, and original target.
Alias targets resolve to current references while original targets remain unchanged.
Authored assertions and inferred proposals remain separate from imported links.
Identical records keep their IDs, revisions, timestamps, indexing jobs, and audit history.

After inspecting the preview, send caller attribution to its `/apply` URL.
Use `{"attribution":{"kind":"agent","label":"knowledge import"}}` as the apply body.
Document, metadata, relationship, revision, audit, change-feed, and indexing effects commit in one transaction.
The server stores relative paths, content hashes, caller claims, bundle roots, and import times separately as provenance.
Database-owned concepts remain editable when their original files or directories are absent.
Embedding availability does not affect import success.

| Status | Meaning |
|---|---|
| `previewed` | The captured input awaits an explicit apply request. |
| `applied` | The transaction committed; `outcome` contains its stored counts and snapshot. |
| `stale` | Corpus content changed after preview creation. Submit a new ID after reconciliation. |
| `expired` | The preview lifetime ended. A fresh preview requires a new ID. |

Any corpus content change invalidates pending previews, including unrelated changes.
The server checks documents, metadata, kind, type, lifecycle, aliases, relationships, and the content change feed.
Indexing-only progress does not invalidate previews.
Apply checks the snapshot inside the write transaction.
Committed apply retries return the original outcome without duplicate effects.
GET returns stale or expired status with 200.
Apply returns 409 for stale previews or conflicts, 410 for expiry, and 404 for unknown IDs.
Capacity exhaustion returns 429.
Invalid paths, YAML, encoding, duplicate references, and exceeded input limits return 400.
Errors use the existing ProblemDetails format.

### Import limits and cleanup

Configure these values under `Cylon:Knowledge:Imports`.
Environment variables use double underscores, such as `Cylon__Knowledge__Imports__MaxDocumentBytes`.
Byte limits measure UTF-8 bytes, not character counts.

| Setting | Default |
|---|---|
| `MaxRequestBytes` | 16 MiB, or 16,777,216 bytes |
| `MaxContentBytes` | 10 MiB, or 10,485,760 bytes |
| `MaxDocumentBytes` | 1 MiB, or 1,048,576 bytes |
| `MaxDocuments` | 1,000 |
| `MaxPathBytes` | 512 bytes per document path and bundle root |
| `MaxPendingBytes` | 50 MiB, or 52,428,800 captured content bytes per database |
| `PreviewLifetime` | `1.00:00:00`, or 24 hours |

Capacity checks include all pending previews in the database.
The server never evicts an unexpired preview to admit another submission.
A cleanup worker runs at startup and once each minute, independently of embedding workers.
Import requests also perform expiry cleanup.
Cleanup removes expired captured content but retains compact status and provenance.
Applied and stale previews release captured content immediately.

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
Relationship responses preserve the supporting evidence reference and revision.
Anchor-only Markdown links resolve to the current document and retain their anchors.
Relationship-history pages include the archive time and use snapshot-bound continuation tokens.
Source-impact queries accept a source reference and `maxDepth` from zero to eight.
Source-impact responses separate direct evidence from downstream candidates and include each candidate's evidence path.
They report partial results when traversal reaches its 500-result bound.

## Concept writes

| Method and path | Purpose |
|---|---|
| `POST /api/knowledge/concepts` | Create a concept with metadata, lifecycle, and caller attribution. |
| `PUT /api/knowledge/concepts/{id}` | Update a concept with caller attribution at the expected revision. |
| `POST /api/knowledge/concepts/{id}/move` | Move a concept with caller attribution and preserve its old alias. |

Updates and moves require one quoted positive revision in `If-Match`.
Successful writes return the new revision in `ETag`.
The API rejects stale revisions with `412 Precondition Failed`.
Writes store document revisions, change-feed entries, and indexing requests in one SQLite transaction.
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

Knowledge concepts and previously stored source projections remain searchable.
New bundle submissions do not create neighboring source projections.
Source-code references remain links to repository files, not copied source documents.
Semantic retrieval uses document-level vectors and does not split oversized content into chunks.
The embedding request disables truncation, so oversized input fails instead of producing a partial-content vector.
Source-impact traversal uses explicit graph edges and does not infer dependencies from similarity.
