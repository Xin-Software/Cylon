---
name: cylon-planning
description: "Use when implementation needs a Cylon plan, acceptance checklist, human agreement, scope revision, or closure."
---

# Plan implementation with Cylon

Read the [shared HTTP protocol](../using-cylon/references/http.md) first.
Use Cylon for the authoritative plan, not a parallel Markdown task plan.

## API discovery

Get the dynamic loopback address from successful `cylon start` or running `cylon status` output.
Run `cylon start` if `cylon status` reports a stopped API.
Set `CYLON_URL` to that exact address without a trailing slash.
Check paths, methods, and schemas in the running API's `$CYLON_URL/openapi/v1.json` before requests:

```sh
curl --silent --show-error --fail-with-body "$CYLON_URL/openapi/v1.json"
```

## Procedure

1. Find relevant plans with `GET /api/plans?page=1&pageSize=25`.
2. Follow all pages before concluding that no relevant plan exists.
3. Read the selected plan through `GET /api/plans/{id}`.
4. Establish the objective, scope, exclusions, risks, and verifiable acceptance criteria with the human.
5. Create or update the draft through the verified HTTP operations.
6. Add acceptance criteria as checklist items.
7. Request human agreement for the exact current revision.
8. Re-read the plan before implementation.
9. Require `status: agreed` and `agreedRevision == revision`.
10. Recheck agreement after any content or checklist change.
11. Report blocked approval instead of implementing unapproved scope.

Agreement records a caller-supplied claim and does not verify human identity.
The user must decide before the agent records agreement when that workflow requires approval.
An agent must not label its own action as human or claim that Cylon verified a person.

Content changes preserve old agreement fields but advance the content revision.
Old agreement does not approve the new revision.
Checklist checked-state changes also change content revision.
Do not report a matching agreement without checking the current detail.

## Requests

These examples assume discovery has set `CYLON_URL`.
Create a draft:

```sh
curl -i --silent --show-error "$CYLON_URL/api/plans" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -d '{"title":"Improve validation","body":"Scope: validate input. Exclusion: storage changes.","attribution":{"kind":"agent","label":"copilot"}}'
```

Creation returns 201, `{"id":"<guid>"}`, and a `Location` header.
Set `PLAN_ID` from that response.
Fetch its detail:

```sh
curl -i --silent --show-error "$CYLON_URL/api/plans/$PLAN_ID"
```

The detail includes `id`, `title`, `body`, `checklist`, `status`, `version`, `revision`, and agreement fields.
It also includes `createdAt` and `updatedAt`.
Each checklist item has `id`, `text`, and `isChecked`.
Agreement fields are `agreedRevision`, `agreedBy`, and `agreedAt`.

Set `PLAN_ETAG` to the quoted response ETag.
Set `PLAN_REVISION` to the body's numeric revision.
Add a criterion:

```sh
curl -i --silent --show-error -X POST "$CYLON_URL/api/plans/$PLAN_ID/checklist" \
  -H "Origin: $CYLON_URL" -H 'Content-Type: application/json' \
  -H "If-Match: $PLAN_ETAG" \
  -d "{\"text\":\"Invalid input has a passing rejection test.\",\"expectedRevision\":$PLAN_REVISION,\"attribution\":{\"kind\":\"agent\",\"label\":\"copilot\"}}"
```

Successful existing-plan mutations return 200 and `{"id":"<guid>"}`.
Re-read the detail before each subsequent mutation.

| Method and suffix after `/api/plans/{id}` | JSON body |
|---|---|
| `PUT /title` | `{"title":"New title","expectedRevision":1,"attribution":{"kind":"agent"}}` |
| `PUT /body` | `{"body":"New scope","expectedRevision":1,"attribution":{"kind":"agent"}}` |
| `PUT /checklist/{itemId}` | `{"text":"New criterion","expectedRevision":1,"attribution":{"kind":"agent"}}` |
| `PUT /checklist/{itemId}/checked` | `{"isChecked":true,"expectedRevision":1,"attribution":{"kind":"agent"}}` |
| `POST /close` | `{"expectedRevision":1,"attribution":{"kind":"agent"}}` |
| `POST /abandon` | `{"expectedRevision":1,"attribution":{"kind":"agent"}}` |

Replace example revision `1` with the current revision.
Use the corresponding fresh ETag for every request.
Only check criteria after verification.
Only close after the agreed completion decision.
Closed and abandoned plans reject changes.

The current HTTP work-item contract cannot set `PlanId`.
Mention the plan ID in the work description when useful.
This text reference does not create a domain link.
