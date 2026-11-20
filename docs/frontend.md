# Cylon frontend

The Cylon API serves its Blazor WebAssembly interface from the same loopback origin.
Open `/` or `/work-items` for Work Items.
Open `/plans` to review and edit existing plans.
Open `/knowledge` to read knowledge documents.

The header provides Plans, Work Items, and Knowledge icon links.
Each link has an accessible name, a tooltip, and a current-page indicator.
The interface has no left navigation drawer.

The Work Items page provides Hierarchy, Board, and Flat List views.
The page header shows the title, a tagline, and the matching and total item counts.
It also shows the Ready, In Progress, Blocked, and Cancelled counts for all loaded items.
The toolbar contains search, status and kind multi-select filters, a view switch, and New work item.
Status and kind filters match any selected value and combine with search using AND.
The default status selection excludes Done and Cancelled.
The default kind selection includes every kind.
An empty status or kind selection returns no matching items.
The toolbar has no plan filter.
Legacy single-value status and kind URL values remain readable.
Repeated status and kind URL values restore multiple selections.
Empty URL values preserve explicit empty selections.
The page removes retired plan-filter URL values without filtering results.
The view switch uses one single-selection MudToggleGroup for Hierarchy, Board, and Flat List.
Exactly one view remains selected, and the URL retains the selected view.
The page loads every required API page and shows matching and unfiltered totals.
The page subscribes to work-item change notifications and debounces bursts into one authoritative refresh.
The server sends `work-item-change` events with `{ id, version }` payloads.
The server sends a `heartbeat` event immediately and every 15 seconds.
The browser reconnects automatically, and the page refreshes once after it reconnects.
The server queues up to 64 changes per subscriber and coalesces overflow into one bounded `work-item-reset` event.
That event has null ID and version fields; the page refreshes authoritative data and safely refreshes the selected item.
An open item refreshes when its panel has no draft.
If an open item changes while you edit it, the page shows a changed-elsewhere notice and preserves your draft.
The Hierarchy view is a workspace with two panes: an explorer and an inspector.
The Work Item Explorer groups compact treegrids under plans with matching work items.
It keeps the No plan group for matching unlinked work items.
Explorer rows show tree connector characters, a folder or leaf icon, a status dot, the title, and a descendant count badge.
Each connector column aligns below its parent chevron.
Each plan group has separate controls to expand the group and open its plan.
Expanding a plan group does not select or load its plan.
The Open plan control selects the plan and opens its editor in the inspector.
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
Press Enter or select an explorer row to open its inspector directly.
The URL keeps the selected explorer row and the inspected item, so links and reloads restore them.
The right inspector pane shows the inspected item or selected plan in Hierarchy view.
Its breadcrumb shows All Work Items, the available ancestors, and the item.
Chips show the status, kind, eight-character short ID, and hierarchy depth.
The associated plan appears below the chips and above the description.
Select the plan link to open its editor in the inspector.
Items without an associated plan show No plan.
The description follows the associated plan.
The Hierarchy section shows a static tree of the parent, current item, and direct children.
Root items show the current item at the top of the tree.
Each child row shows a folder or leaf icon, a status dot, and its descendant count.
Use Add child in the Hierarchy section to open the child creation form.
The full ancestor path stays in the breadcrumb.
There is no separate Ancestry section.
The Dependencies section has separate Depends on and Required by lists.
Each dependency row shows its status and title, and opens that item.
The lists show empty and unavailable states.
Unknown dependency IDs stay visible.
The inspector does not show generic Related links or sequential IDs.
Verification criteria, lifecycle controls, and execution and review history follow these sections.
Select a breadcrumb, parent, child, dependency, or dependent item to inspect it.
Inspector navigation keeps the selected explorer row.
Screens 768 pixels wide or larger show the explorer and inspector panes side by side.
Screens narrower than 768 pixels show one Hierarchy stage at a time: explorer or inspector.
Select an explorer row to open the inspector stage.
Use Back to return to the explorer.
Focus moves to the inspector, and Back restores focus to the selected explorer row.
Close or Escape in the inspector stage returns to the explorer.
A link with a branch and an item opens the inspector stage.
Plan editor Back returns to the work item or explorer that opened it.
Plan editor navigation prompts before discarding unsaved changes.
The plan inspector reuses the full editor for title, body, checklist, acceptance, and lifecycle actions.
It shows plan status, revision, version, checklist progress, and agreement information.
It keeps the editor's ETag, revision, reload, failure, and draft safeguards.
Closed and abandoned plans remain read-only.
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
Work Items uses viewport-based sizing without changing Plans or Knowledge page sizing.
The Work Items explorer, inspector, Board columns, Flat List, and item panels scroll independently.
The layout keeps the document within one CSS pixel of the viewport dimensions.
Explorer status dots keep a fixed 0.45rem width and height and do not shrink.
Board keeps plan groups, status sections, child expansion, and item details.
Flat List keeps its plan column, sorting, item details, and parent-path navigation.
Both views preserve the shared status, kind, and search filters.
The Plans page keeps its existing editor and status filter.
The Knowledge page keeps its existing read-only document browser.

Run responsive focus unit tests with `node --test tests/Cylon.Tests.Frontend/Browser/work-item-panel.test.mjs`.
Run `tests/Cylon.Tests.Frontend/Browser/work-item-panel-accessibility.js` through Playwright against the worktree's loopback application.
The panel browser test intercepts API reads and does not mutate repository records.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-interactions.js` through Playwright against the worktree's loopback application.
This read-only scenario checks Board section toggles and detail panel activation by keyboard and mouse.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-hierarchy-interactions.js` through Playwright against the worktree's loopback application.
This read-only scenario mocks API GET requests and verifies deep hierarchy filtering, inspector navigation, Board, and Flat List views.
At 1440 pixels, it also checks direct explorer selection, the static inspector tree, and dependencies.
Inspector navigation must preserve the selected explorer row.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-responsive-scale.js` through Playwright against the worktree's loopback application.
This scenario mocks API reads, rejects non-GET requests, and checks 344 items, keyboard access, and panel scrolling.
It checks Hierarchy, Board, Flat List, and open item inspectors at 390x844, 1024x768, 1440x900, and 1440x600.
Every measured document dimension may exceed its viewport by no more than one CSS pixel.
It also checks direct Hierarchy selection, Back focus restoration, a deep link, and status-dot geometry.
At 1440 pixels, it checks the explorer and inspector panes side by side.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-plan-inspector.js` through Playwright against the worktree's loopback application.
This scenario mocks all API reads and intercepts the plan title save with a controlled fixture.
It checks the plan editor's conditional title save and authoritative detail reload without shared-record writes.
Run `node --test tests/Cylon.Tests.Frontend/Browser/work-item-changes.test.mjs` for debounce, reconnect, and overflow-reset checks.
Run `tests/Cylon.Tests.Frontend/Browser/work-items-live-updates.js` through Playwright against the worktree's loopback application.
This read-only scenario checks safe detail refresh, overflow resets, notification debounce, draft preservation, and reconnect refresh.

The Knowledge Catalog uses the document list and detail APIs.
Use Previous and Next to browse document pages.
Enter part of a reference in Filter by reference to find matching documents across all pages.
Select a document to see its title, description, type, tags, sources, and relationships.
The Markdown renderer formats the document body and displays raw HTML as text.
Follow a relationship link to open another document.
Use browser Back or Forward to revisit a document.
Use All documents to return to the Catalog.
Use Load more content when the API returns another content range.
Use Load more relationships when the API returns another relationship page.
Use Retry after a failed read.
The Catalog provides read-only browsing.

Run `tests/Cylon.Tests.Frontend/Browser/knowledge-structured-fields.js` through Playwright against a candidate API with a disposable database.
Create the linked target, structured concept, and isolated concept through the concept API before running the scenario.
Use the references and field values in the scenario.
Add the `documents` edge from the structured concept to the linked target.
The scenario uses controlled responses to verify cross-page filtering, safe Markdown rendering, and relationship error recovery.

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
