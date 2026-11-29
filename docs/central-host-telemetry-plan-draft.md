# Draft plan: Central host and trace collection

## Status

This draft captures the design discussion. It is not an agreed implementation plan.
Record the reviewed plan and acceptance checklist in Cylon before implementation.

## Objective

Run one local Cylon host for multiple projects. Collect optional agent traces in global storage.
Retain traces within configurable time and storage limits. Keep core functions available when telemetry fails.

## Project and host

- A Cylon project represents one logical Git repository.
- A host serves multiple registered projects with explicit project context on scoped operations.
- Linked Git worktrees share their Git common directory and project records.
- Separate clones require explicit linking. Remote URLs may help users identify a match.
- Repository commands require Git and fail early when Git is absent.
- Host start, status, and stop commands work outside a Git repository.
- Repository commands select the registered project from the current worktree.
- Relink a moved checkout to its existing project.
- Removing a Git worktree leaves its central Knowledge workspace data intact.
- A detached worktree can access project work items but not branch-bound knowledge.
- `cylon init` registers the current named worktree as a Knowledge workspace.
- An uninitialized linked worktree can access project work. Knowledge operations require initialization.
- Knowledge workspaces retain branch-specific isolation and require explicit selection.
- The CLI checks whether the host is running and starts it when needed.
- Run at most one managed host per user on each machine.
- Concurrent starts discover or start the same host.
- The host starts the API. When telemetry is enabled, it starts the Collector and SQLite writer.
- Run the telemetry storage service when retained traces need inspection or cleanup.
- When collection is disabled, start storage on demand and stop it after use.
- The API queries traces through the storage service, which owns telemetry database access.
- The host starts the writer before the Collector.
- The host supervises each process and retries failed telemetry processes with a delay.
- The host can gracefully stop and restart each supervised service without restarting itself.
- Apply telemetry configuration changes through service lifecycle operations.
- When telemetry is disabled, stop the Collector, then drain and stop the writer.
- Restart the API after an unexpected exit and report it unavailable until ready.
- Show each service state and its most recent failure in `cylon status`.
- `cylon stop` stops services and the shared host for all projects.
- `cylon stop` affects only the current user's managed host.
- Stop the Collector first and drain the writer during host shutdown.
- Report the service and address for a port conflict instead of choosing another endpoint.
- Project registration is explicit.
- `cylon init` registers an unlinked repository and reuses an existing registration.
- Project display names default to the repository directory name and can be changed.
- Project names produce unique URL slugs. Project IDs remain stable identifiers.
- Reject a name when its slug belongs to another project.
- Renaming changes the slug and releases the old slug for reuse. Do not redirect old URLs.
- `/projects/{slug}` opens the project's existing workspace view.
- `/projects` lists registered projects. Unknown slugs show a project-not-found page.
- `/` shows a basic landing page. Its long-term content remains undecided.
- The landing page links to projects and telemetry.
- Project-scoped API requests use the stable project ID.
- Reject a rename when its new slug belongs to another project.
- Slugs use lowercase letters, digits, and hyphens. Reject names that produce an empty slug.
- Users can rename projects in the web interface. Registration uses the CLI's local Git context.
- After a rename, navigate the open project view to its new URL.
- The web project list shows names and slugs. Unregistration uses the CLI.
- The UI selects a Knowledge workspace within the project.
- The workspace selector shows unavailable worktrees as unavailable.
- Browser tabs can hold independent project contexts.
- Plans and work items remain accessible when project checkouts are unavailable.
- Global telemetry is accessible without selecting a project.
- The CLI lists registered projects and their linked checkouts.
- Registration creates an empty central project. Migration is separate future work.
- Ignore existing repository-local Cylon data folders. Do not delete them automatically.
- Local initialization reads tracked `knowledge-events` and installs knowledge Git hooks.
- Adapt the hooks to communicate with the central host through the local client.
- Knowledge hooks start the host when needed and report failure if it cannot start.
- A Knowledge workspace remains bound to its named branch.
- Reject its knowledge requests after a branch switch until that branch returns.
- Unregistering a project leaves its data on disk. Deletion is a separate explicit action.
- Unregistering a project removes all its checkout links.
- Registering that checkout again creates a new project. Permanent deletion is outside this slice.
- Keep projects visible when linked checkouts are missing and mark those checkouts unavailable.
- The host owns application persistence. Clients use the API to access it.
- Keep host configuration in the central Cylon application data directory.
- Default the data directory to a configurable location under the user's home directory.
- Use separate application databases per project and a global telemetry store.
- Local clients, users, and agents perform Git and repository filesystem operations.
- The host does not require access to repository files.
- Bind the API and telemetry endpoints to loopback. Give each endpoint a stable address.
- Manage host components through the CLI. Report host readiness and component health separately.
- Make start and stop idempotent. Recover safely from interrupted operations and stale state.

## Trace collection

- Disable the OTLP receiver by default. Let the user enable it for the local host.
- Harness configuration controls whether a sender exports traces to the receiver.
- Use an official OpenTelemetry Collector and a standard OTLP receiver.
- Distribute the Collector with Cylon for Linux and Windows.
- Upgrade the bundled Collector through Cylon releases.
- Treat trace delivery as best effort and report known rejected data.
- Report any platform verification gap before release.
- Configure TLS for the local OTLP endpoint and provide certificate setup guidance.
- Create and renew the local OTLP certificate automatically.
- Restart the Collector when certificate renewal requires it.
- Report certificate failures as telemetry failures while keeping the API available.
- Report invalid telemetry configuration without preventing the API from starting.
- Receive OTLP over HTTPS. Use a fixed default port and allow configuration of an alternative.
- Accept OTLP JSON and protobuf over HTTPS.
- Document the local certificate and verify HTTPS with a mock sender.
- Document manual telemetry configuration. CLI configuration commands are future work.
- Apply manual configuration changes by restarting affected services without restarting the host.
- Collect traces only. Accept compatible senders without a client allowlist.
- Preserve received spans and their attributes in global SQLite storage.
- Preserve received OpenTelemetry structure and values alongside any indexes.
- Store one logical span per trace ID and span ID, using the latest received data.
- Accept late spans and update the trace view when they arrive.
- Treat received trace fields as potentially sensitive. Senders control their exported content.
- Provide a UI page to inspect received span data, including attributes and events, and filter by time.
- Allow inspection while spans arrive. Show available spans when their parents are missing.
- Allow users to purge all retained traces explicitly from the telemetry page.
- Allow trace inspection and purge while collection is disabled.
- Report storage service failures on the telemetry page while other API functions continue.
- Purge affects all projects and senders. Collection continues after the purge.
- Purge removes stored traces on a best-effort basis. Buffered traces may appear afterward.
- The UI reports whether purge completed or failed.
- Filter spans by start time. Let users expand traces to inspect their available hierarchy.
- Display received resource and instrumentation scope attributes.
- Support trace ID filtering and paginated trace lists.
- Show recent traces first and provide manual refresh.
- Display unknown attributes without a harness-specific mapping.
- Use bounded batching and in-memory buffering. Select Collector components during design and verification.
- Buffer traces while the host restarts a failed writer, up to the buffer limit.
- Keep the writer running while the host restarts a failed Collector.
- Bound shutdown drain time and report a timeout. Buffered traces can be lost on process termination.
- Keep telemetry failure independent of core application availability.
- Report telemetry health, rejected data, and storage consumption.
- Benchmark representative trace rates and sizes across varying numbers of active agents.

## Retention

- Default to a maximum retention period of 30 days.
- Measure retention from first receipt of each span. Retries do not extend that period.
- Run retention cleanup periodically, including while collection is disabled.
- Run cleanup at host startup for traces that expired during downtime.
- Keep a trace visible while any spans remain, including after partial expiry.
- Default to configurable soft and hard storage limits of 10 GB and 15 GB.
- At the soft limit, remove older traces even when they are younger than 30 days.
- Remove the oldest retained telemetry first.
- Continue size cleanup until storage falls below the soft limit.
- Reject configuration where the soft limit is not below the hard limit.
- At the hard limit, reject new traces and report degraded telemetry.
- Resume ingestion after storage falls below the soft limit.
- Apply the same rules to traces for active work and pending retrospectives.
- Choose size accounting and SQLite partitioning based on simplicity and measured behavior.
- Preserve work records and retrospective findings after raw traces expire.

## Correlation and retrospectives

Correlation remains a later experiment. Do not require agents to repeat execution IDs during work.
Inspect actual harness traces and certificate compatibility in that later experiment.
Look for reliable links to work executions and delegated agents.
Leave telemetry unassociated when no explicit reliable link exists.
Retrospectives may consume available traces and retain condensed findings, rather than full traces.
When traces have expired or are unavailable, report the evidence gap.

## Acceptance checklist

- [ ] One local host serves two registered projects concurrently with explicit project selection.
- [ ] Linked worktrees share project work and retain branch-specific knowledge isolation.
- [ ] A separate clone joins an existing project only through explicit linking.
- [ ] Existing repository-local Cylon data folders remain untouched.
- [ ] CLI lifecycle operations discover, start, stop, and recover the host reliably.
- [ ] The host stops and restarts individual services without restarting itself.
- [ ] The host retries failed telemetry services with a delay and reports repeated failures.
- [ ] Core API operations remain available when telemetry is disabled or unhealthy.
- [ ] The host can enable or disable telemetry and supervises the Collector and SQLite writer.
- [ ] A mock sender exports OTLP traces over TLS to the local Collector.
- [ ] Received spans and attributes persist in global SQLite storage and can be inspected in the UI.
- [ ] Batching and buffering remain bounded under representative concurrent agent workloads.
- [ ] Configurable time and size policies remove eligible traces and reclaim storage.
- [ ] The hard limit degrades telemetry and reports rejected traces without blocking core functions.
- [ ] Retrospective records remain available after raw trace retention removes their evidence.

## Implementation sequence and checks

1. Map existing host, workspace, and filesystem dependencies. Check the migration boundary against current code.
2. Build central host discovery and lifecycle. Check concurrent starts, shutdown, and interruption recovery.
3. Add project registration and scoped persistence. Check multiple projects, worktrees, and explicit clone linking.
4. Move repository operations to local clients. Check branch isolation and existing folders.
5. Integrate the Collector, TLS, and global SQLite trace storage. Check raw span preservation and restart recovery.
6. Add retention and storage limits. Check expiry, disk reclamation, and hard-limit behavior.
7. Exercise representative agent workloads. Record throughput, disk use, queue growth, and trace loss.
8. Verify mock trace capture, inspection, retention, and service recovery.

## Open design work

- Select the Collector-to-SQLite integration and delivery guarantees.
- Define stable endpoint selection, certificate lifecycle, and local trust setup.
- Define the minimum trace inspection and query capabilities.
- Select the storage layout and cleanup method after measurement.
- Define benchmark workload profiles and acceptance thresholds from observed trace volumes.
- Design client-side Git operations against current behavior.

Migration, external hosting, Docker deployment, authentication, metrics, logs, and automated trace correlation are future work.
