---
name: knowledge-review
description: "Use when reviewing the oldest X Cylon knowledge concepts against current code, recording findings, or correcting unsupported claims."
---

# Review Cylon knowledge concepts

Use this skill for a requested periodic review of knowledge concepts.
Review only concepts. Do not review source projections, indexes, or logs.
Treat current repository files as evidence. Treat stored concepts as claims to check.
Follow the [Cylon knowledge skill](../cylon-knowledge/SKILL.md) for concept reads and revision-safe updates.

## Prepare the queue

1. Read the shared [HTTP protocol](../using-cylon/references/http.md).
2. Run `cylon status` from the repository.
3. Start the API only when it is stopped and this review needs it.
4. Set `CYLON_URL` to the exact address from successful CLI output.
5. Fetch `$CYLON_URL/openapi/v1.json` before using a route or request body.
6. Select the workspace using the shared HTTP protocol.
7. Confirm that the review queue and review-write routes match this skill.
8. Request the oldest requested number of concepts from `/api/knowledge/reviews/queue`.
9. Follow continuation tokens until the queue contains the requested number.
10. Restart if the API rejects a token because the corpus changed.
11. Report when the queue contains fewer concepts than requested.

Use `pageSize` up to 200. Keep each query and token unchanged across pages.
The queue returns never-reviewed concepts first, then outdated or unresolved reviews, then older completed reviews.
The queue uses a stable order and rejects tokens after corpus changes.

## Check each concept

1. Read the complete current concept through `/api/knowledge/documents/by-reference`.
2. Follow range continuation tokens until the full Markdown is available.
3. Record its reference, revision, sources, and any completeness warnings.
4. Check each factual claim against the current cited code and relevant current files.
5. Inspect nearby code when a cited line moved or no longer supports the claim.
6. Confirm each source path exists before using it as evidence.
7. Preserve claims that current code supports.
8. Correct claims only when current code provides clear evidence.
9. Record uncertainty when evidence is incomplete, ambiguous, or unavailable.
10. Keep unrelated concepts, relationships, and wording unchanged.

Use findings with a claim, an assessment, and concrete evidence.
Cite repository paths and line numbers in evidence when available.
Use `supported`, `corrected`, or `uncertain` as finding assessments.
Do not infer that search scores prove a claim.
Do not treat a source-impact candidate as a proven dependency.

## Save corrections and review results

1. If a claim needs correction, update the concept through its conditional PUT route.
2. Preserve its complete fields, including tags, sources, lifecycle, and Markdown.
3. Send the quoted current document revision in `If-Match`.
4. Re-read each successful update and confirm its content and new revision.
5. Record one review after checking each concept, including concepts with no findings.
6. Set the review outcome to `accurate`, `updated`, or `needsFollowUp`.
7. Use `needsFollowUp` when any material claim remains uncertain or unresolved.
8. Preserve every unresolved finding when the same review also records corrections.
9. Include the final reviewed revision in `If-Match` on the review write.
10. Send root caller attribution with `kind` set to `agent`.
11. Capture the response and confirm its reviewed revision matches the current concept.

The review write does not change concept content or its revision.
A review record stores its time, reviewed revision, outcome, summary, findings, and attribution.
A later concept edit makes its prior review outdated.

If the content revision changes during review, re-read the concept and check it again.
Never retry a stale write without reconciling the current concept.
Do not record a completed review when you could not inspect the full concept or required evidence.

## Report

Report the requested count, completed count, and any skipped concepts.
List each reviewed reference, reviewed revision, outcome, and review record ID.
Summarize corrections and unresolved claims with their evidence limits.
Report stale-token, API, or write failures with the affected concept and status.
