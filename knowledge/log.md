# Bundle Update Log

## 2026-11-08
* **Initialization**: Created the bundle from the repository source code at an uncommitted `main` branch.
* **Creation**: Added concepts for [architecture](/architecture/index.md), [results](/results/index.md), [framework](/framework/index.md), [domain](/domain/index.md), [conventions](/conventions/index.md), and [playbooks](/playbooks/index.md).
* **Verification**: Ran `dotnet test Cylon.slnx`. All 143 tests passed. Concepts covered by these tests carry a `process:dotnet-test` verification.

## 2026-11-09
* **Update**: The API host loads static web asset manifests in every environment. See [frontend](/architecture/frontend.md).
* **Update**: The API exposes Scalar at `/scalar` and raw JSON at `/openapi` and `/openapi/v1.json` in every environment.
  See [local HTTP API](/architecture/local-http-api.md).
* **Update**: `Cylon.Cli` packs as the `Cylon.Cli` .NET tool with the published API under `tools/net10.0/any/api/`.
  The frontend project fixes hosted publish placeholders. See [repository-local CLI](/architecture/repository-local-cli.md).

## 2026-11-19
* **Update**: The Hierarchy view is a three-pane workspace with an explorer, a branch table, and an inspector.
  Board and Flat List panels restore focus to the selected item's Show details button. See [frontend](/architecture/frontend.md).
