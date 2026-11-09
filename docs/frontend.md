# Cylon frontend

The Cylon API serves its Blazor WebAssembly interface from the same loopback origin.
Open `/` or `/work-items` for the Work Items board.
Open `/plans` to review and edit existing plans.

The Work Items board filters by status and kind.
It loads every matching API page and shows the returned totals.
Select a work item to view its description, dependencies, and verification criteria.
The frontend does not create or mutate work items.

The Plans page lists plans by API page.
Use the status filter to find closed or abandoned plans.
Select a plan to view its revision, status, and checklist progress.
Save the title and body separately.
Add, edit, remove, reorder, and check checklist items.
Closed and abandoned plans remain read-only.

Plan changes use the current quoted ETag and content revision.
The frontend reloads server state after each successful mutation.
Failed requests preserve the current drafts.
Stale-version conflicts require an explicit reload.
Read timeouts show an error and a retry control.
Save timeouts and connection failures can leave the change outcome unknown.
These failures preserve drafts and disable further changes until an explicit reload succeeds.
Failed refreshes after successful changes also require an explicit reload.
Failed reloads preserve drafts and keep changes disabled.
Successful explicit reloads replace drafts with the latest server values.

Run the application with:

```sh
dotnet run --project src/Cylon.Api/Cylon.Api.csproj
```

Run the frontend regression tests with:

```sh
dotnet test tests/Cylon.Tests.Frontend/Cylon.Tests.Frontend.csproj
```
