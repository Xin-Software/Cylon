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
  - id: work-items-page
    resource: ../../src/Cylon.Frontend/Pages/WorkItems.razor
    title: Work Items page
  - id: work-item-status-section
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemStatusSection.razor
    title: Collapsible lifecycle sections and cards
  - id: frontend-styles
    resource: ../../src/Cylon.Frontend/wwwroot/css/app.css
    title: Card hierarchy and interaction styles
  - id: plans-page
    resource: ../../src/Cylon.Frontend/Pages/Plans.razor
    title: Plans page
  - id: plan-editor
    resource: ../../src/Cylon.Frontend/Components/Plans/PlanEditor.razor
    title: Plan editor
  - id: layout
    resource: ../../src/Cylon.Frontend/Layout/MainLayout.razor
    title: Header navigation
  - id: work-items-navigation
    resource: ../../src/Cylon.Frontend/Layout/WorkItemsNavLink.cs
    title: Root route navigation alias
  - id: work-item-panel
    resource: ../../src/Cylon.Frontend/Components/WorkItems/WorkItemPanel.razor
    title: Work item dialog panel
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
    title: Native dialog focus lifecycle
  - id: knowledge-page
    resource: ../../src/Cylon.Frontend/Pages/Knowledge.razor
    title: Read-only Knowledge page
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

# Work Items

The Work Items page filters status and kind through `/api/work-items`.
The typed client requests every API page for work items and plans before the board displays results.
Only the latest status or kind filter request can update results, errors, or loading state.
The board resolves plan titles and groups items under their plans, with unplanned items under `No plan`.
Each plan group contains lifecycle sections in the domain's status order.
Only statuses with matching items render sections.
Zero matches show one page-level message while filters and totals remain visible.
Plan data failures show an error instead of treating linked items as unplanned.
Native section buttons expose `aria-expanded` and `aria-controls`, with labels and counts visible when collapsed.
Done and Cancelled start collapsed; nonterminal sections start expanded.
The page owns collapse choices per plan and status, so filters and data refresh cannot reset recreated sections.
Choices remain when a section disappears and returns during the current page session.
Navigation away or browser reload resets these choices.
Cards use native buttons with wrapping titles, plan-title subtitles, secondary kind labels, and theme-based hover, selection, and focus states.
Cards omit full identifiers; details retain them.
Selecting an item opens its complete existing details in a large right-side native dialog.
`WorkItemDetails` preserves descriptions, dependencies, verification criteria, and record values.
The board remains mounted behind the panel.
The native dialog traps keyboard focus and restores the trigger's focus on close.
The close button and Escape close the panel.
The panel fills screens narrower than 768 pixels.
The panel reloads authoritative item details, a quoted ETag, and execution and review histories.
It exposes readiness, execution start and completion, review, recovery, cancellation, and unblocking.
Blocking requires a failed or abandoned execution followed by an Unresolved failure review.
The UI labels this decision "Unresolved: block after this execution".
It exposes no direct block action.
Blocked items can return to Ready through unblocking after the cause is resolved.
Successful review closes an item as Done; no direct close action bypasses review.
Terminal items expose inspection only.
Every mutation uses browser attribution and the current item's ETag.
Criterion reviews require an explicit result for every criterion.
Lifecycle forms use native selects because global popup layers cannot receive input outside a modal native dialog.
Recovery decomposition requires a clear resolution and direct child specifications.
The UI creates recovery children without additional criteria or dependencies.
The API accepts complete child specifications.
Start and review require an active actor; completion requires the recorded executor.
The panel does not provision actors.
Mutations disable controls until the item and both histories refresh.
Only a successful refresh permits a success notice.
HTTP 409 and 412 lock mutations until an explicit reload succeeds.
Transport failures, timeouts, server errors, and failed refreshes also require an explicit reload.
Rejected actions retain drafts and report the status, problem code, and trace ID.
Operators must reconcile retained drafts against current state before retrying.
Successful mutations refresh the board without optimistic status changes.

# Knowledge

The Knowledge page reads `/api/knowledge/documents` and `/api/knowledge/documents/by-reference`.
List pagination uses opaque continuation tokens and retains previous-page tokens.
Detail reads display escaped Markdown text without rendering HTML.
Load more content appends ranges from the document's revision-bound continuation token.
Generation guards prevent superseded reads from changing content, errors, or loading state.
Loading, empty, error, and retry states cover document browsing.
The page does not expose search or mutations.

# Plans

The Plans page uses API page controls and a status filter.
Only the latest page request can update plans, totals, errors, or loading state.
The page labels the existing `Closed` status as `Completed` in rows and status filters.
The editor uses the same label and preserves the `Closed` API value.
Selecting a row loads its authoritative detail and quoted ETag.
Only the current detail selection can update the editor, and Back invalidates pending detail loads.
Read timeouts show an explicit error and retain the retry control.
Page handlers do not request cancellation; generation guards ignore failures from superseded requests.
Title, body, and checklist mutations send `X-Cylon-Client: browser`, `If-Match`, and `expectedRevision`.
Accept plan sends the saved revision to `POST /api/plans/{id}/agreement` through the same mutation helper.
The frontend uses browser attribution and never provisions an actor.
The API requires its configured active human browser actor.
Acceptance rejects unsaved title, body, checklist-text, and new-item drafts.
Draft fields update immediately, so acceptance remains disabled while the user types.
Busy, terminal, conflict, and refresh-required states also block acceptance.
Agreement details show actor ID, time, revision, and outdated acceptance after content edits.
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
