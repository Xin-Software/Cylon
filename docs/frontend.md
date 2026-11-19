# Cylon frontend

The Cylon API serves its Blazor WebAssembly interface from the same loopback origin.
Open `/` or `/work-items` for the Work Items board.
Open `/plans` to review and edit existing plans.
Open `/knowledge` to read knowledge documents.

The header provides Plans, Work Items, and Knowledge icon links.
Each link has an accessible name, a tooltip, and a current-page indicator.
The interface has no left navigation drawer.

The Work Items page provides Hierarchy, Board, and Flat List views.
The page header shows the title, a tagline, and the matching and total item counts.
It also shows the Ready, In Progress, Blocked, and Cancelled counts for all loaded items.
The toolbar contains search, the status, kind, and plan filters, the view switch, and New work item.
Search, status, kind, and plan filters apply across all views.
The page loads every required API page and shows matching and unfiltered totals.
The page subscribes to work-item change notifications and debounces bursts into one authoritative refresh.
The server sends `work-item-change` events with `{ id, version }` payloads.
The server sends a `heartbeat` event immediately and every 15 seconds.
The browser reconnects automatically, and the page refreshes once after it reconnects.
The server queues up to 64 changes per subscriber and coalesces overflow into one bounded `work-item-reset` event.
That event has null ID and version fields; the page refreshes authoritative data and safely refreshes the selected item.
An open item refreshes when its panel has no draft.
If an open item changes while you edit it, the page shows a changed-elsewhere notice and preserves your draft.
The Hierarchy view is a workspace with three panes: an explorer, a branch, and an inspector.
The left Work Item Explorer groups compact treegrids by plan.
Explorer rows show tree connector characters, a folder or leaf icon, a status dot, the title, and a descendant count badge.
Each connector column aligns below its parent chevron.
Search matches titles, descriptions, and displayed short IDs.
Search expands matching branches without changing saved expansion choices.
You can collapse a search-expanded branch until the search text changes.
Use Expand all and Collapse all to change expandable rows in the current filtered scope.
Collapse all also hides search-expanded descendants until the search text changes or you expand them again.
Expand all asks for confirmation when that scope exceeds 200 rows.
Use Arrow Up and Arrow Down to move between visible rows.
Use Arrow Right to expand a branch or move to its first child.
Use Arrow Left to collapse a branch or move to its parent.
Use Home and End to move to the first or last visible row.
Press Enter or select an explorer row to show it in the branch and inspector panes.
The URL keeps the selected branch and the inspected item, so links and reloads restore them.
The centre branch pane shows the selected explorer row as a branch.
Its Children and All Descendants tabs list direct children or all descendants with their counts.
Active filters also apply to these rows and counts.
Sort the branch table by title or updated time in either direction.
Select a branch row to inspect it without changing the selected branch.
On narrow screens, the branch table scrolls horizontally inside its pane.
The right inspector pane shows the inspected item in Hierarchy view.
Its breadcrumb shows All Work Items, the available ancestors, and the item.
Chips show the status, kind, eight-character short ID, and hierarchy depth.
The description follows the chips.
The Hierarchy section shows the parent or "— (Root)" and the direct children.
Each child row shows a folder or leaf icon, a status dot, and its descendant count.
Use Add child in the Hierarchy section to open the child creation form.
The Ancestry section lists the root-to-item chain with short IDs.
The Relationships section shows the child count, the plan, dependencies, and dependent items.
Select the plan link to open that plan on the Plans page.
The inspector does not show generic Related links or sequential IDs.
Verification criteria, lifecycle controls, and execution and review history follow these sections.
Select a breadcrumb, parent, child, ancestor, dependency, or dependent item to inspect it.
These selections change only the inspected item and keep the selected branch.
Screens 1280 pixels wide or larger show the explorer, branch, and inspector panes side by side.
Screens from 768 to 1279 pixels wide show the inspector below the explorer and branch panes.
Screens narrower than 768 pixels show one Hierarchy stage at a time: explorer, branch, or inspector.
Select an explorer row to open the branch stage.
Select a branch row to open the inspector stage.
Use Back to return to the previous stage.
Focus moves to the new stage, and Back returns focus to the originating row.
Close or Escape in the inspector stage returns to the branch stage.
A link with a branch and an item opens the deepest stage that the link can show.
The Board groups branch roots by plan and lifecycle status.
Active filters select board roots; expanded children keep their own statuses.
Expand a root to inspect its children and their own lifecycle statuses.
Root cards show descendant progress without duplicating children across statuses.
The Flat List shows matching items in a compact table.
Sort by title, short ID, parent path, kind, status, plan, or updated time.
Select a parent path link to open that ancestor in the details panel.
Use New work item to create a work item.
In Board and Flat List views, selecting a work item opens a non-modal right-side panel on screens 768 pixels wide or larger.
The panel stays beside the current view and preserves its view, filters, search, and expansion state.
On narrower screens, the Board and Flat List panel becomes a modal dialog and covers the full screen.
The mobile dialog keeps keyboard focus inside and isolates the obscured page from interaction and assistive technology.
Resizing to desktop restores the non-modal panel and background interaction.
The panel links to available parents, ancestors, children, dependencies, and items that depend on the selected item.
Use the Details tab for descriptions, record values, dependencies, and verification criteria.
Use the Children tab for direct children and progress across direct children and all descendants.
Progress totals exclude Cancelled items and do not change item status.
Use Add child to create one Backlog child for an eligible parent.
The child inherits the parent's plan and uses the current parent ETag.
Terminal parents and parents with an active execution or pending review cannot accept children.
Stale versions lock child creation until you reload current parent and child data.
Domain rejections show the API status, code, detail, and trace ID.
Conflicts, transport failures, server errors, and failed refreshes lock child creation until you reload.
After an uncertain outcome, inspect the child list before another attempt.
Use the Activity tab for lifecycle controls and execution and review history.
Only the selected tab appears in the keyboard tab order.
Use Left and Right arrows to select and focus adjacent tabs.
Use Home and End to select the first and last tabs.
Select a relationship to update the panel without closing it or losing the current view context.
Successful lifecycle changes reload related items, so the panel shows new recovery children even with active filters.
Accepted changes also refresh related items when the detail refresh fails.
Successful manual reloads refresh related items again.
Use the close button or Escape to close the panel.
The panel moves focus to itself when it opens or changes selection.
The browser returns keyboard focus to the selected item's Show details button when the panel closes.

Run responsive focus unit tests with `node --test tests/Cylon.Tests.Frontend/Browser/work-item-panel.test.mjs`.
Run `tests/Cylon.Tests.Frontend/Browser/work-item-panel-accessibility.js` through Playwright against the worktree's loopback application.
The panel browser test intercepts API reads and does not mutate repository records.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-interactions.js` through Playwright against the worktree's loopback application.
This read-only scenario checks Board section toggles and detail panel activation by keyboard and mouse.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-hierarchy-interactions.js` through Playwright against the worktree's loopback application.
This read-only scenario mocks API GET requests and verifies deep hierarchy filtering, inspector navigation, Board, and Flat List views.
At 1440 pixels, it also checks explorer selection, Children and All Descendants tabs, and row inspection.
Row inspection must change only the inspector and the `item` URL parameter.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-responsive-scale.js` through Playwright against the worktree's loopback application.
This scenario mocks API reads, rejects non-GET requests, and checks 322 items, keyboard access, and page overflow at 390 pixels across all views.
It also checks the staged Hierarchy flow, Back controls, focus, and a deep link at 390 pixels, and the three panes at 1440 pixels.
Run `node --test tests/Cylon.Tests.Frontend/Browser/work-item-changes.test.mjs` for debounce, reconnect, and overflow-reset checks.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-live-updates.js` through Playwright against the worktree's loopback application.
This read-only scenario checks safe detail refresh, overflow resets, notification debounce, draft preservation, and reconnect refresh.

The Knowledge page uses the existing document list and detail APIs.
Use Previous and Next to browse document pages.
Select a document to read its Markdown as plain text.
Use Load more content when the API returns another content range.
Loading, empty, and error states provide feedback.
Use Retry after a failed read.
The page does not provide search or mutations.

The Plans page lists plans by API page.
Use the status filter to find closed or abandoned plans.
Select a plan to view its revision, status, and checklist progress.
Save the title and body separately.
Add, edit, remove, reorder, and check checklist items.
Closed and abandoned plans remain read-only.

A user must approve the current saved revision before selecting Accept plan.
Save or discard title, body, checklist, and new-item drafts before acceptance.
Acceptance sends `{"attribution":{"kind":"human"}}` as an unverified caller claim and does not select or register an actor.
Acceptance uses the agreement endpoint, the quoted ETag, and the saved revision.
The page shows caller attribution when present and any historical actor ID as a legacy claim, with time and revision.
The claim does not verify identity or authorize the decision.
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
