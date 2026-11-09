# Local work item HTTP API

The API exposes work items over loopback HTTP. It stores work items and audit events in SQLite.
Work-item routes do not provide caller authentication, retries, or idempotency keys.

For the intended repository-local workflow, see [Repository-local use and CLI](repository-local-use.md).
The CLI process commands remain future work.
For plan routes and their content-revision rules, see [Local plan HTTP API](local-plans-api.md).
Optional API control routes are implemented when a control token is configured.

## Run the API

Run the API from the repository root:

```sh
dotnet run --project src/Cylon.Api/Cylon.Api.csproj
```

The default launch profile listens on `http://localhost:5280`.
The server binds the IPv4 and IPv6 loopback addresses.
The host accepts only `localhost` and literal loopback IP addresses.
It rejects wildcard, non-loopback, and DNS host names.

The server reads `ASPNETCORE_URLS` and other URL overrides.
Every configured URL must use HTTP and a loopback host.
For example, `ASPNETCORE_URLS=http://localhost:5281` selects port 5281.
`ASPNETCORE_URLS=http://127.0.0.1:0` requests an OS-assigned IPv4 loopback port.
The default port and configured fixed-port behavior remain unchanged.
The server rejects direct Kestrel endpoint overrides.
The server does not redirect local HTTP to HTTPS.

## API reference

Open `/scalar` to view the Scalar API reference.
Scalar loads the canonical OpenAPI document from `/openapi/v1.json`.
Both `/openapi` and `/openapi/v1.json` return the OpenAPI JSON directly with status 200.
These routes remain available in Development and Production, including when the CLI starts the API.
Use the running API address for each path.
The existing loopback checks and mutation requirements still apply.
The OpenAPI document describes the work item, plan, and knowledge operations.
It excludes optional `/_cylon/health` and `/_cylon/shutdown` routes and the unmatched `/api/{**path}` fallback.
These routes retain their runtime behavior.

## Optional lifecycle control

Set a non-empty `Cylon__Api__ControlToken` value to expose the lifecycle routes.
Without this setting, the API does not expose these routes.
Both routes require one matching `X-Cylon-Control-Token` header.
Missing or incorrect tokens return 401.

```sh
Cylon__Api__ControlToken=YOUR_RANDOM_TOKEN dotnet run --project src/Cylon.Api/Cylon.Api.csproj
curl -i http://localhost:5280/_cylon/health \
  -H 'X-Cylon-Control-Token: YOUR_RANDOM_TOKEN'
```

`POST /_cylon/shutdown` returns 202 and requests graceful host shutdown after the response completes.
The existing mutation middleware still applies.
Send `X-Cylon-Client: agent` and a JSON content type:

```sh
curl -i -X POST http://localhost:5280/_cylon/shutdown \
  -H 'X-Cylon-Control-Token: YOUR_RANDOM_TOKEN' \
  -H 'X-Cylon-Client: agent' \
  -H 'Content-Type: application/json' \
  -d '{}'
```

The control token manages lifecycle only.
It does not authenticate work-item API callers.
The CLI does not yet start, discover, report, or stop API processes.

The default database path is `Data/work-items.sqlite`, relative to the process working directory.
Set `Cylon__Api__DatabasePath` to use another file.
The server creates the containing directory when required.

## Audit attribution

Every mutation requires `X-Cylon-Client: browser` or `X-Cylon-Client: agent`.
The server selects the actor ID from its configuration.
It does not accept an actor ID from the request body.

The default browser actor ID is `11111111-1111-4111-8111-111111111111`.
The default agent actor ID is `22222222-2222-4222-8222-222222222222`.
Set `Cylon__Api__BrowserActorId` or `Cylon__Api__AgentActorId` to override either value.
Each configured value must be a nonempty GUID.
These stable IDs provide local audit attribution only.
They do not identify or authenticate a caller.
The API does not seed actor records for these IDs.

Browser mutations must include a same-origin `Origin` header.
The server rejects cross-origin mutations.
Mutations also require a JSON content type and the custom client header.
These requirements block ordinary cross-site form submissions.
They do not replace authentication or protect against code already running on the local machine.

## Application callers

HTTP routes and payloads remain unchanged.
.NET callers import `Cylon.Application.Contracts.WorkItems` for messages, enums, supporting DTOs, and read models.
The definitions are in `src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs`.
Callers use `Cylon.Application.Contracts.MutationContext` from `src/Cylon.Application.Contracts/MutationContext.cs`.
Commands accept GUIDs instead of domain identity wrappers.
They return `WorkItemIdResponse` or `WorkItemIdsResponse` instead of domain IDs.
`GetWorkItemQuery` accepts a GUID and returns the contract `WorkItemReadModel`.
`ListWorkItemsQuery` returns `PagedResponse<WorkItemReadModel>` with contract enum filters and an optional GUID parent ID.

Handlers remain in `Cylon.Application.WorkItems`.
Application performs domain conversions and preserves domain validation.
The API keeps its response wrappers and uses contract enums without changing the OpenAPI wire shape.

## Routes

All routes use `/api/work-items`.
The JSON contract uses camel-case property names, GUID strings, and string-only enum values.

| Method and route | Purpose | Success |
|---|---|---|
| `POST /api/work-items` | Create an item. | 201, `{ "id": "..." }`, and a `Location` header. |
| `GET /api/work-items/{id}` | Read one item. | 200 with the item and a quoted version `ETag`. |
| `GET /api/work-items` | Read a page of items. | 200 with `page`, `pageSize`, `totalCount`, `unfilteredTotalCount`, `totalPages`, and `items`. |
| `POST /api/work-items/{id}/ready` | Mark an item ready. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/cancel` | Cancel an item. | 200, `{ "id": "..." }`. |
| `PUT /api/work-items/{id}/dependencies` | Replace dependencies. | 200, `{ "id": "..." }`. |
| `PUT /api/work-items/{id}/verification-criteria` | Replace verification criteria. | 200, `{ "id": "..." }`. |
| `POST /api/work-items/{id}/decomposition` | Create child items. | 200, `{ "ids": ["..."] }`. |

List queries accept `page`, `pageSize`, `status`, `kind`, and `parentId`.
`page` defaults to 1.
`pageSize` defaults to 25 and cannot exceed 100.
Invalid values return 400 instead of being clamped.
The list order uses creation time descending, then ID descending.
Filters use enum names such as `status=backlog` and `kind=general`.

The create request uses `title`, `description`, and `kind`.
The cancel request uses `reason`.
The dependencies request uses `dependencies`, an array of GUIDs.
The criteria request uses `verificationCriteria`, an array of objects with `id`, `description`, `verificationMethod`, and optional `verificationHint`.
The decomposition request uses a `children` array.
Each child has a temporary `referenceId`, a `parentId`, a title, description, kind, dependencies, and verification criteria.
The server replaces each temporary child reference with a new item ID.
Child parent and dependency references can point to the parent item or another child reference.

The ready route accepts an empty JSON object.

Example create request:

```sh
curl -i http://localhost:5280/api/work-items \
  -H 'Content-Type: application/json' \
  -H 'X-Cylon-Client: agent' \
  -d '{"title":"Review API","description":"Review the local API","kind":"general"}'
```

Example conditional mutation:

```sh
curl -i -X POST http://localhost:5280/api/work-items/ITEM_ID/ready \
  -H 'Content-Type: application/json' \
  -H 'X-Cylon-Client: agent' \
  -H 'If-Match: "1"' \
  -d '{}'
```

## Preconditions and errors

Every mutation to an existing item requires one quoted positive 32-bit decimal value without leading zeros in `If-Match`.
Use the version from the detail response `ETag`.
The server does not perform a read after a successful mutation.
Therefore, a successful mutation returns an identifier without a new `ETag`.

| Condition | Status | Problem code |
|---|---:|---|
| Missing `If-Match` | 428 | `precondition_required` |
| Malformed, weak, wildcard, or multiple `If-Match` values | 400 | `invalid_precondition` |
| Stale item version | 412 | `stale_version` |
| Invalid input or domain validation | 400 | `invalid_request` |
| Business rule violation | 409 | `business_rule_violation` |
| Missing item or route | 404 | `not_found` |
| Unsupported request content type | 415 | `json_required` |
| Unexpected server error | 500 | `internal_error` |

Every error uses ProblemDetails with `code` and `traceId` fields.
Unexpected errors do not expose internal messages.
The production OpenAPI document is available at `/openapi/v1.json`.

The API does not make creation idempotent.
If a client loses a create response, it should inspect the list before repeating the request.
