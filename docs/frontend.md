# Cylon frontend

The Cylon API serves its Blazor WebAssembly interface from the same loopback origin.
Open `/` or `/work-items` for the Work Items board.
Open `/plans` to review and edit existing plans.
Open `/knowledge` to read knowledge documents.

The header provides Plans, Work Items, and Knowledge icon links.
Each link has an accessible name, a tooltip, and a current-page indicator.
The interface has no left navigation drawer.

The Work Items board filters by status and kind.
It loads every matching work item and plan API page before it shows results.
The board groups items by plan and shows unplanned items under `No plan`.
Each plan group contains only lifecycle sections with matching items.
Each section header shows its status and matching count.
Use the header button to expand or collapse that section.
The button supports Enter and Space.
Done and Cancelled start collapsed.
All other populated sections start expanded.
Section choices remain per plan and status during filters and data refresh on the current page.
Leaving the page or reloading the browser resets these choices.
An empty repository or a filter without matches shows one page-level message.
Plan data errors show an error and retry control instead of placing linked items under `No plan`.

Cards emphasize titles and show plan titles and kind labels as secondary text.
Long titles wrap within the card.
Cards show hover, selection, and keyboard focus states.
Full identifiers remain in the details panel.
Select a work item to view its description, dependencies, and verification criteria.
The right-side panel preserves the board and shows the existing record values.
The panel fills narrow screens.
Use the close button or Escape to close the panel.
The browser returns keyboard focus to the selected work item.
The frontend does not create or mutate work items.

The Knowledge page uses the existing document list and detail APIs.
Use Previous and Next to browse document pages.
Select a document to read its Markdown as plain text.
Use Load more content when the API returns another content range.
Loading, empty, and error states provide feedback.
Use Retry after a failed read.
The page does not provide search or mutations.

The Plans page lists plans by API page.
Use the status filter to find completed or abandoned plans.
The interface labels the existing `Closed` status as `Completed`.
The API and stored status remain `Closed`.
Select a plan to view its revision, status, and checklist progress.
Save the title and body separately.
Add, edit, remove, reorder, and check checklist items.
Closed and abandoned plans remain read-only.

Use Complete plan to close a Draft or Agreed plan.
Use Abandon plan to abandon a Draft or Agreed plan.
Neither action requires agreement, checklist completion, or completed work items.
Save or discard title, body, checklist, and new-item drafts before either action.
Busy mutations, terminal plans, unresolved conflicts, and required refreshes disable both actions.
Each action uses browser attribution, the current quoted ETag, and the saved revision.
The page reloads authoritative plan state after each successful action.

Use Accept plan to record human acceptance of the current saved revision.
Save or discard title, body, checklist, and new-item drafts before acceptance.
The action requires the API's configured active human browser actor.
The frontend does not create actors or change their identity.
Acceptance uses the existing agreement endpoint with browser attribution, the quoted ETag, and the saved revision.
The page shows the agreement actor ID, time, and revision.
Content edits can make an agreement outdated.
Review the changed plan before accepting its current revision again.
Terminal plans, ongoing mutations, unresolved conflicts, and required refreshes disable acceptance.
The action uses the same authoritative refresh and failure safeguards as other plan changes.

Plan changes use the current quoted ETag and content revision.
The frontend reloads server state after each successful mutation.
Failed requests preserve the current drafts.
Stale-version conflicts require an explicit reload.
Domain conflicts and server errors also require an explicit reload.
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

The browser interaction regression uses the available Playwright MCP tool without additional packages.
Start the application from the implementation worktree.
Navigate the browser to that host's `/work-items` route.
Run `browser_run_code_unsafe` with `filename` set to the absolute path of this file:

```text
tests/Cylon.Tests.Frontend/Browser/work-items-interactions.js
```

If the MCP file root excludes the worktree, pass the file contents through the tool's `code` parameter instead.
The test intercepts work item reads with isolated fixtures.
It rejects mutation requests and removes its route handler after execution.
It activates rendered controls with Enter, Space, and mouse clicks.
It checks independent expansion, visible counts, and each selected card's title and full identifier in details.
Assertion failures fail the tool call.
Success returns `result: "PASS"`.
