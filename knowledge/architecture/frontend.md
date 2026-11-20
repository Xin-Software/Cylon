---
type: Architecture Pattern
title: Cylon frontend
description: Same-origin Blazor WebAssembly application, API client, and page behaviors.
tags: [architecture, frontend, blazor, api]
sources:
  - id: frontend-project
    resource: ../../src/Cylon.Frontend/Cylon.Frontend.csproj
    title: Cylon.Frontend project
  - id: api-host
    resource: ../../src/Cylon.Api/Program.cs
    title: Static asset endpoint and middleware order
  - id: api-settings
    resource: ../../src/Cylon.Api/appsettings.json
    title: Static asset fallback configuration
  - id: frontend-api
    resource: ../../src/Cylon.Frontend/Api/CylonApiClient.cs
    title: Typed API client
  - id: create-work-item-api
    resource: ../../src/Cylon.Api/WorkItems/CreateWorkItemEndpoint.cs
    title: Create work item API
  - id: plan-contracts
    resource: ../../src/Cylon.Application.Contracts/Plans/PlanContracts.cs
    title: Plan read models
  - id: execution-contracts
    resource: ../../src/Cylon.Application.Contracts/WorkExecutions/WorkExecutionContracts.cs
    title: Execution read models
  - id: review-contracts
    resource: ../../src/Cylon.Application.Contracts/WorkReviews/WorkReviewContracts.cs
    title: Review read models
  - id: work-items-page
    resource: ../../src/Cylon.Frontend/Pages/WorkItems.razor
    title: Work Items page
  - id: work-item-view-state
    resource: ../../src/Cylon.Frontend/WorkItems/WorkItemViewState.cs
    title: Multi-select work item filters and URL state
  - id: work-item-view-state-script
    resource: ../../src/Cylon.Frontend/wwwroot/js/workItemViewState.js
    title: Expansion storage and tree row focus
  - id: work-item-changes-script
    resource: ../../src/Cylon.Frontend/wwwroot/js/workItemChanges.js
    title: Debounced work item change stream
  - id: work-item-tree
    resource: ../../src/Cylon.Frontend/WorkItems/WorkItemTree.cs
    title: Client-side work item hierarchy index and traversal
  - id: work-item-explorer-models
    resource: ../../src/Cylon.Frontend/WorkItems/WorkItemExplorerModels.cs
    title: Filtered hierarchy rows and plan groups
  - id: work-item-status-section
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemStatusSection.razor
    title: Collapsible lifecycle sections and cards
  - id: work-item-explorer
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemExplorer.razor
    title: Hierarchy explorer and plan selection controls
  - id: work-item-inspector-pane
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemInspectorPane.razor
    title: Work item and plan inspectors
  - id: frontend-styles
    resource: ../../src/Cylon.Frontend/wwwroot/css/app.css
    title: Work Items viewport, panel scrolling, and status dots
  - id: plans-page
    resource: ../../src/Cylon.Frontend/Pages/Plans.razor
    title: Plans page
  - id: plan-editor
    resource: ../../src/Cylon.Frontend/Components/Plans/PlanEditor.razor
    title: Plan editor
  - id: attribution-display
    resource: ../../src/Cylon.Frontend/Components/AttributionClaim.razor
    title: Unverified caller and legacy attribution display
  - id: layout
    resource: ../../src/Cylon.Frontend/Layout/MainLayout.razor
    title: Header navigation
  - id: work-items-navigation
    resource: ../../src/Cylon.Frontend/Layout/WorkItemsNavLink.cs
    title: Root route navigation alias
  - id: work-item-panel
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemPanel.razor
    title: Docked work item detail panel
  - id: work-item-child-create
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemChildCreation.razor
    title: Child creation form and mutation safeguards
  - id: work-item-details
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemDetails.razor
    title: Complete existing work item details
  - id: work-item-lifecycle
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemLifecycle.razor
    title: Lifecycle controls and status explanations
  - id: work-item-lifecycle-state
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemLifecycle.razor.cs
    title: Conditional mutations and authoritative refresh
  - id: work-item-history
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemHistory.razor
    title: Execution and immutable review history
  - id: recovery-children
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemRecoveryChildren.razor
    title: Direct recovery child specifications
  - id: panel-script
    resource: ../../src/Cylon.Frontend/wwwroot/js/workItemPanel.js
    title: Work item panel focus lifecycle
  - id: knowledge-page
    resource: ../../src/Cylon.Frontend/Pages/Knowledge.razor
    title: Read-only Knowledge Catalog
  - id: knowledge-markdown
    resource: ../../src/Cylon.Frontend/Components/Knowledge/KnowledgeMarkdown.razor
    title: Knowledge Markdown renderer
---

# Hosting and shell

`Cylon.Api` serves the WebAssembly application from the same origin.
The host maps static asset endpoints so fingerprinted panel module imports resolve.
Framework and static-file middleware run before explicit routing.
The static asset catch-all fallback is disabled to preserve unknown-route and disabled-control responses.
Static-file middleware still serves unlisted physical assets.
The host loads static web asset manifests in every environment, so build output serves the frontend without `wwwroot`.
Published API output serves the frontend from `wwwroot` and does not need the source tree.
The frontend project supplies its source HTML to the hosted publish placeholder step.
This makes published `index.html` reference fingerprinted `_framework` files.
The API host maps unknown `/api` paths to JSON 404 responses before the frontend fallback.
The loopback host check runs before static assets pass through without response buffering.
The shell uses one dark `MudTheme` for palette and typography.
The app bar and SVG favicon use `wwwroot/images/icon.svg`; the app bar image has the accessible name `Cylon`.
The header replaces the left drawer with accessible Plans, Work Items, and Knowledge icon links.
Links provide tooltips and `aria-current` page state.
`WorkItemsNavLink` also recognizes the root route as Work Items.

# Caller attribution rollout

The client targets the approved caller-attribution contract.
Every UI mutation sends `{"attribution":{"kind":"human"}}` in its JSON body.
The client omits `X-Cylon-Client` and never sets `Origin`.
The browser supplies `Origin` automatically.
The UI does not expose agent execution starts.
Agent starts from other clients must supply provider and model values.
The UI displays supplied caller claims as unverified.

# Work Items

`WorkItemTree` indexes work items by ID and parent.
Items without a parent or with a missing parent are roots.
Iterative depth-first traversal has no fixed depth limit and visits each ID once per traversal.
The pure filter projection keeps direct matches and their complete ancestor paths, marks ancestors as context, and omits unmatched branches.
The toolbar stores view, status and kind selection sets, search, and selected-item state in the URL.
The default status selection excludes Done and Cancelled; the default kind selection includes every kind.
Repeated `status` and `kind` query parameters store selections.
An empty status or kind parameter stores an explicit empty selection.
The page reads legacy single-value status and kind parameters.
The page removes legacy plan-filter parameters and never applies them.
All views load the complete paginated item collection and apply filters locally.
Status and kind filters match any selected value, and search combines with both filters using AND.
An empty status or kind selection produces no matches.
Board applies status and kind filters to branch roots.
Plan names group matching items in Hierarchy and Board views; the toolbar has no plan filter.
Those views show only groups that contain matching work items, including No plan for matching unlinked items.
Work-item search matches title, description, and the displayed eight-character ID prefix.
Hierarchy mode loads unfiltered items so matching descendants keep their ancestor context.
During search, hierarchy rows expand their matching paths without changing saved per-node expansion choices.
The chevron, keyboard, and click toggles use the effective row state; collapsing a search-forced row lasts until the search changes.
The typed client requests every API page for work items and plans before rendering.
When the API omits an unfiltered count, filtered requests load the unfiltered count separately.
Only the latest status or kind filter request can update results, errors, or loading state.
The page subscribes to `/api/work-items/changes` through browser `EventSource` interop.
It debounces notifications and re-fetches the complete work item list without optimistic updates.
The server sends `work-item-change` events with `{ id, version }` payloads.
The server sends a `heartbeat` event immediately and every 15 seconds.
Each subscriber buffers at most 64 changes and one coalesced overflow signal.
Overflow sends `work-item-reset` with null ID and version fields.
Reconnect and reset events always refresh the list.
They refresh the selected item only when no draft exists.
An open item refreshes its detail and histories only when its panel has no draft.
Changes to an open item show a changed-elsewhere notice and preserve active drafts.
The page header shows the title, tagline, matching and total counts, and Ready, In Progress, Blocked, and Cancelled counts.
Status counts use all loaded items and ignore active filters.
Hierarchy renders a two-pane workspace with an explorer and an inspector.
The explorer groups rows by plan and renders compact ARIA treegrids with tree connector characters, node icons, status dots, and descendant counts.
The connector characters follow visible siblings and ancestor branches, and assistive technology ignores them.
Connector columns use the monospace character width and align below their parent expanders without inherited letter spacing.
Treegrids expose row level, sibling position, sibling count, expansion, and selection state.
Each plan group has a separate expand control and plan-open control.
Expanding a group does not select or load its plan.
The plan-open control loads its plan into the shared inspector.
Arrow Up and Down move between visible rows. Arrow Right expands a branch or enters its first child.
Arrow Left collapses a branch or moves to its parent. Home and End move to the first and last visible rows.
Enter or a row click selects the explorer item and opens its inspector.
The `branch` and `item` URL parameters keep the selected explorer row and inspected item.
`WorkItemInspectorPane` renders the Hierarchy inspector without tabs; Board and Flat List keep the tabbed `WorkItemPanel`.
The inspector shows a breadcrumb, title, status, kind, short-ID, and depth chips.
The associated plan appears below the chips and above the description.
Its link opens that plan in the inspector; an unlinked item shows No plan.
The description follows the associated plan.
Its Hierarchy section shows a static tree of the parent or root marker, current item, and direct children.
Direct child rows show descendant counts and have an Add child toggle.
The toggle hides `WorkItemChildCreation` with the `hidden` attribute, so drafts survive while it is closed.
The breadcrumb keeps the full ancestor path; the inspector has no separate Ancestry section.
Its Dependencies section shows separate Depends on and Required by lists with status, title, and item navigation.
Each dependency list has empty and unavailable states; unknown dependency IDs stay visible.
Verification criteria and `WorkItemLifecycle` with history follow the dependency lists.
Inspector navigation changes only the `item` URL parameter and keeps `branch`.
The inspector stays a non-modal complementary region at every width and does not use the panel dialog script.
Below 768 pixels, the workspace `data-stage` attribute shows only the explorer or inspector pane.
Explorer selection opens the inspector stage.
Back and close return to the explorer; CSS hides Back at 768 pixels or wider.
On load, a valid `item` URL parameter opens the inspector stage.
Inspector close returns keyboard focus to the selected explorer row.
When the inspector opened a plan from an item, plan Back returns to that item.
Otherwise, plan Back returns to the explorer.
The plan inspector embeds the existing `PlanEditor` and shows its title, body, status, revision, version, checklist, progress, and agreement.
It reuses the plan editor's title, body, checklist, acceptance, completion, abandonment, and reload behavior.
It preserves ETag checks, expected revisions, terminal restrictions, caller displays, and failed-write safeguards.
Plan selection changes prompt before discarding unsaved edits.
`focusStage` in `workItemViewState.js` moves focus only when the focused element left the layout, so wide layouts keep their focus.
`WorkItemLifecycle.RefreshFromNotificationAsync` renders after its load because the parent calls it outside an event handler.
Plan groups and tree branches expand independently. The page renders only rows inside expanded groups and branches.
Expand All and Collapse All change expandable nodes in the current filtered hierarchy scope.
Collapse All suppresses search-forced expansion in that scope until search text changes or the user expands those nodes.
Expand All asks for confirmation when the scope contains more than 200 rows.
Board groups matching branch roots by plan and lifecycle status.
Expanded board rows include all descendants with their own statuses.
Each root card shows descendant progress from the shared tree summary.
Flat List renders matching items in a compact table with sortable title, short ID, parent path, kind, status, plan, and updated columns.
Parent paths include available ancestors from root to immediate parent, and each ancestor link navigates the details panel.
All view selections persist in the URL.
Totals show filtered matches and the full unfiltered item count.
The page distinguishes an empty workspace from filtered-empty results and retains loading, API error, and retry states.
The single-selection `MudToggleGroup` switches Hierarchy, Board, and Flat List.
It keeps one view active and retains keyboard selection and URL view state.
The compact create dialog posts a backlog work item with human caller attribution and reloads the current view.
If active filters hide the new item, the page clears those filters and reloads so the item appears.
The board resolves plan titles and groups items under their plans, with unplanned items under `No plan`.
Each plan column contains lifecycle sections in the domain's status order.
Only statuses with matching items render sections.
Filtered-empty results show one page-level message while filters and totals remain visible.
Plan data failures show an error instead of treating linked items as unplanned.
Native section buttons expose `aria-expanded` and `aria-controls`, with labels and counts visible when collapsed.
Done and Cancelled start collapsed; nonterminal sections start expanded.
The page owns collapse choices per plan and status, so filters and data refresh cannot reset recreated sections.
Choices remain when a section disappears and returns during the current page session.
Browser session storage keeps these choices across reloads in the same tab.
Cards use native buttons with wrapping titles, plan-title subtitles, secondary kind labels, and theme-based hover, selection, and focus states.
Cards omit full identifiers; details retain them.
In Board and Flat List views, selecting an item opens its complete details in a non-modal complementary panel.
Screens 768 pixels wide or larger dock the panel beside the current view.
Narrower screens display the panel as a full-screen modal dialog. The Hierarchy inspector does not use this dialog.
The current view remains mounted, and selection-only URL changes do not reload it.
The panel provides Details, Children, and Activity tabs.
Tabs use roving tabindex and automatic selection with Left, Right, Home, and End keys.
The panel script focuses the selected tab after rendering and prevents arrow-key page scrolling.
Details shows the description, supported record values, dependencies, and verification criteria.
Children shows direct children and progress for direct children and all descendants.
Progress excludes Cancelled items from its totals and does not change item status.
Activity keeps lifecycle controls and execution and review history together.
`WorkItemDetails` preserves descriptions, dependencies, verification criteria, and record values.
The panel provides navigation to available ancestors, parents, direct children, and dependencies.
Selecting a related item updates the panel and preserves other URL context.
The panel focuses itself when it opens or changes the selected item.
The close button and Escape close the panel and restore focus to the selected row.
`restoreWorkItemFocus` focuses a row with `tabindex`; otherwise it focuses the row's Show details button.
The desktop panel does not trap keyboard focus.
The panel script switches mobile semantics to `dialog` with `aria-modal`.
It traps mobile Tab navigation and makes background sibling branches inert.
Resizing to desktop or releasing the panel restores prior inert states and removes mobile isolation.
The panel shows plan names from the plan list or the plan ID when no name is available.
The panel reloads authoritative item details, a quoted ETag, and execution and review histories.
The Children tab creates one child through `POST /api/work-items/{id}/decomposition`.
Each child uses its parent's current quoted ETag and human caller attribution.
The API creates children in Backlog and inherits the parent's plan.
Terminal parents and parents with an active execution or pending review disable child creation with an explanation.
A stale version locks creation until explicit reload fetches authoritative parent and related-item state.
Domain rejections show the API status, code, detail, and trace ID.
Conflicts, transport failures, server errors, and failed post-write refreshes lock the form until explicit reload.
Ambiguous outcomes retain the draft and require users to inspect refreshed children before retrying.
It exposes readiness, execution start and completion, review, recovery, cancellation, and unblocking.
Blocking requires a failed or abandoned execution followed by an Unresolved failure review.
The UI labels this decision "Unresolved: block after this execution".
It exposes no direct block action.
Blocked items can return to Ready through unblocking after the cause is resolved.
Successful review closes an item as Done; no direct close action bypasses review.
Terminal items expose inspection only.
Every mutation sends human caller attribution and the current item's ETag.
Criterion reviews require an explicit result for every criterion.
Lifecycle forms use native selects to preserve the existing keyboard and input behavior.
Recovery decomposition requires a clear resolution and direct child specifications.
The UI creates recovery children without additional criteria or dependencies.
The API accepts complete child specifications.
The panel does not select or provision actors.
Execution and review history displays separate caller claims for starts, completion, and review.
It marks provider/model metadata as unverified and keeps historical actor IDs as legacy claims.
Unknown legacy roles stay unknown, and null self-review states do not imply identity or independence.
Historical self-review values remain unverified legacy claims.
Lifecycle mutations disable controls until the item and both histories refresh.
Only a successful refresh permits a success notice.
Lifecycle HTTP 409 and 412 responses lock controls until an explicit reload succeeds.
Lifecycle transport failures, timeouts, server errors, and failed refreshes also require an explicit reload.
Invalid JSON and missing ETags show an invalid-response error and require an explicit reload.
The lifecycle classifies invalid responses only around API refresh reads.
JSON and invalid-operation exceptions from callbacks do not become invalid-response errors or reload locks.
Rejected actions retain drafts and report the status, problem code, and trace ID.
Operators must reconcile retained drafts against current state before retrying.
Successful mutations refresh the board without optimistic status changes.
They also invalidate and reload the panel's unfiltered related items, so active filters cannot hide new recovery children.
Accepted writes notify the page even when the lifecycle detail refresh fails.
Successful manual reloads also notify the page, but initial detail loads do not.

Board keeps plan groups, status sections, child expansion, and item details.
Flat List keeps its plan column, sorting, item details, and parent-path navigation.
Both views preserve the shared status, kind, and search filters.
Work Items layout uses viewport-based height and minimum-height rules scoped to its page container.
Explorer, Hierarchy inspector, Board columns, Flat List, and item panels scroll inside their own regions.
The responsive browser scenario checks document overflow against the viewport with a one-pixel tolerance.
Explorer status dots use fixed 0.45rem width, height, and flex basis.
The dots retain circular geometry inside narrow and deeply nested rows.
These viewport and scroll rules do not change Plans or Knowledge page behavior.

# Knowledge

The host serves `/knowledge` in every environment.
The Catalog lists knowledge documents in a table.
The Knowledge page reads `/api/knowledge/documents`, `/api/knowledge/documents/by-reference`, and `/api/knowledge/relationships/query`.
List pagination uses opaque continuation tokens and retains previous-page tokens.
The reference filter matches case-insensitive substrings across all document pages.
The filter index uses one corpus snapshot and rejects results older than the latest observed list.
The `document` query parameter selects a document and supports direct links and browser history.
A new document selection moves focus to its heading.
Detail views display title, description, type, tags, sources, and bidirectional relationships as separate fields.
Links on incoming and outgoing relationships open other known documents.
The current document and unresolved targets remain plain text.
Relationship pagination uses the query continuation token and retains earlier relationship rows.
Load more content appends ranges from the document's revision-bound continuation token.
The Markdown renderer formats the accumulated body and escapes raw HTML.
The renderer permits relative links and the HTTP, HTTPS, and mailto schemes.
Generation guards prevent superseded document and relationship reads from changing content, errors, or loading state.
Loading, empty, error, and retry states cover documents and relationships.
Invalid relationship responses show a retry error while the body stays visible.
The Knowledge Catalog provides read-only browsing.

# Plans

The Plans page uses API page controls and a status filter.
Only the latest page request can update plans, totals, errors, or loading state.
The page labels the existing `Closed` status as `Completed` in rows and status filters.
The editor uses the same label and preserves the `Closed` API value.
Selecting a row loads its authoritative detail and quoted ETag.
A `plan` query parameter selects that plan when the page loads.
Only the current detail selection can update the editor, and Back invalidates pending detail loads.
Read timeouts show an explicit error and retain the retry control.
Page handlers do not request cancellation; generation guards ignore failures from superseded requests.
Title, body, and checklist mutations send caller attribution, `If-Match`, and `expectedRevision`.
Accept plan sends the saved revision to `POST /api/plans/{id}/agreement` through the same mutation helper.
The plan read model includes current agreement attribution.
Acceptance rejects unsaved title, body, checklist-text, and new-item drafts.
Draft fields update immediately, so acceptance remains disabled while the user types.
Busy, terminal, conflict, and refresh-required states also block acceptance.
Agreement details show caller attribution, any legacy actor ID claim, time, revision, and outdated acceptance after content edits.
The page states that an agreement claim does not verify identity or authorize the decision.
Nonterminal plans support reacceptance of their current saved revision.
Each successful mutation reloads authoritative plan state and its ETag.
Complete closes a Draft or Agreed plan; Abandon abandons either status.
Neither action requires agreement, checklist completion, or completed work items.
Both actions use browser attribution, the current plan ETag, and its saved revision.
Unsaved drafts, busy state, terminal plans, conflicts, and required refreshes disable both actions.
Failed mutations retain current drafts.
Stale-version failures require an explicit reload before users can retry.
Closed and abandoned plans disable all mutation controls.
Conflicts disable mutation controls until a successful explicit reload.
HTTP 409 and 412 responses lock mutations for explicit reconciliation.
Server errors leave mutation outcomes unknown and require an explicit reload.
Mutation timeouts and connection failures leave the outcome unknown and require a successful explicit reload.
Failed post-mutation refreshes also lock mutations until an explicit reload succeeds.
These failures retain drafts and clear the busy state, including when a reload times out.
Page headings use semantic `h1` elements for navigation focus.
