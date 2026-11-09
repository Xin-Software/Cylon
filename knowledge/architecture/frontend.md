---
type: Architecture Pattern
title: Cylon frontend
description: Same-origin Blazor WebAssembly application, API client, and page behaviors.
tags: [architecture, frontend, blazor, api]
sources:
  - id: frontend-project
    resource: ../../src/Cylon.Frontend/Cylon.Frontend.csproj
    title: Cylon.Frontend project
  - id: frontend-api
    resource: ../../src/Cylon.Frontend/Api/CylonApiClient.cs
    title: Typed API client
  - id: work-items-page
    resource: ../../src/Cylon.Frontend/Pages/WorkItems.razor
    title: Work Items page
  - id: plans-page
    resource: ../../src/Cylon.Frontend/Pages/Plans.razor
    title: Plans page
  - id: plan-editor
    resource: ../../src/Cylon.Frontend/Components/Plans/PlanEditor.razor
    title: Plan editor
---

# Hosting and shell

`Cylon.Api` serves the WebAssembly application from the same origin.
The host loads static web asset manifests in every environment, so build output serves the frontend without `wwwroot`.
Published API output serves the frontend from `wwwroot` and does not need the source tree.
The frontend project supplies its source HTML to the hosted publish placeholder step.
This makes published `index.html` reference fingerprinted `_framework` files.
The API host maps unknown `/api` paths to JSON 404 responses before the frontend fallback.
The loopback host check runs before static assets pass through without response buffering.
The shell uses one dark `MudTheme` for palette and typography.

# Work Items

The Work Items page filters status and kind through `/api/work-items`.
The typed client requests every API page before the board displays results.
Only the latest status or kind filter request can update results, errors, or loading state.
The board groups items by status in the domain's lifecycle order.
Selecting an item expands its description, dependencies, verification criteria, and record values.
The page does not expose work-item mutations.

# Plans

The Plans page uses API page controls and a status filter.
Only the latest page request can update plans, totals, errors, or loading state.
Selecting a row loads its authoritative detail and quoted ETag.
Only the current detail selection can update the editor, and Back invalidates pending detail loads.
Read timeouts show an explicit error and retain the retry control.
Page handlers do not request cancellation; generation guards ignore failures from superseded requests.
Title, body, and checklist mutations send `X-Cylon-Client: browser`, `If-Match`, and `expectedRevision`.
Each successful mutation reloads authoritative plan state and its ETag.
Failed mutations retain current drafts.
Stale-version failures require an explicit reload before users can retry.
Closed and abandoned plans disable all mutation controls.
Conflicts disable mutation controls until a successful explicit reload.
Mutation timeouts and connection failures leave the outcome unknown and require a successful explicit reload.
Failed post-mutation refreshes also lock mutations until an explicit reload succeeds.
These failures retain drafts and clear the busy state, including when a reload times out.
Page headings use semantic `h1` elements for navigation focus.
