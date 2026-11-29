# Idea: Centralised Cylon Host and Agent Telemetry

## Overview

Evolve Cylon from a repository-scoped application into a centralised, multi-repository host that provides knowledge management, work item management, agent coordination and execution telemetry through a single runtime.

The host should manage the lifecycle of its constituent processes, providing a unified operational experience through the existing CLI.

This architectural evolution should also enable Cylon to collect, retain and interrogate agent execution telemetry through OpenTelemetry, providing the evidence necessary for execution reviews and continuous improvement of agent skills, tools and workflows.

## Objectives

- Eliminate the requirement for a separate Cylon instance per repository.
- Simplify runtime lifecycle management and recovery.
- Provide stable API, MCP and telemetry endpoints.
- Support both locally managed and externally hosted Cylon instances.
- Introduce agent telemetry collection without assuming ownership of the agent runtime.
- Remain as harness-agnostic as reasonably practicable.
- Provide structured execution evidence for execution reviews.
- Control the storage and retention of potentially substantial telemetry volumes.

## Architectural Principles

- Cylon remains independent of agent execution runtimes.
- The user interacts with a single product, regardless of the number of underlying processes.
- Repositories are registered workspaces rather than independent application deployments.
- Application functionality must not depend on access to the client's filesystem.
- Telemetry is an optional capability and must not compromise core application functionality.
- Standard protocols and established infrastructure should be preferred over bespoke implementations.
- Local and external deployments should use the same application architecture.

## 1. Centralised Host

Introduce a single Cylon host responsible for serving multiple registered repositories.

The host manages the lifecycle of the components required to deliver Cylon's functionality.

```text
Cylon Host
├── Application API
│   ├── REST API
│   ├── MCP Server
│   └── Web Interface
├── OpenTelemetry Collector
└── Telemetry Processing
```

The precise process boundaries should be determined during architectural development. Components may operate as hosted services or independently managed child processes where appropriate.

The OpenTelemetry Collector should be distributed alongside Cylon and must not require separate installation or administration.

### User Experience

The existing CLI remains the primary interface for managing Cylon.

```bash
cd ~/repositories/my-project
cylon start
```

The CLI should ensure that the host is available and, where appropriate, register or resolve the current repository.

Subsequent invocations from other repositories should reuse the existing host rather than create additional instances.

The user should not be required to understand or manage individual runtime components.

### Lifecycle Management

The existing lifecycle management mechanism has demonstrated reliability issues associated with process termination, stale state files and ambiguous runtime state.

The new host architecture should reconsider the lifecycle management mechanism rather than simply extending the existing implementation.

The host should support:

- Reliable instance discovery.
- Single-instance enforcement.
- Component health reporting.
- Graceful shutdown.
- Recovery from unexpected process termination.
- Idempotent start and stop operations.
- Bounded startup and shutdown timeouts.
- Recovery from interrupted lifecycle operations.

Persisted state should not be treated as authoritative evidence that a process is running.

Investigate platform-appropriate mechanisms for host discovery, process ownership and inter-process communication.

Distinguish between host availability, application readiness and individual component health.

## 2. Deployment Models

Cylon should support two primary deployment models.

### Managed Host

The CLI is responsible for provisioning and managing a locally running Cylon host.

This represents the default developer experience.

### External Host

The CLI connects to an independently running Cylon host, potentially located on another machine.

The CLI does not assume responsibility for the lifecycle of an external host.

Illustrative configuration:

```yaml
runtime:
  mode: managed
  endpoint: http://localhost:5100
  telemetryEndpoint: http://localhost:4318
```

```yaml
runtime:
  mode: external
  endpoint: https://cylon.example.com
  telemetryEndpoint: https://telemetry.example.com
```

Application functionality should be equivalent across both deployment models.

External hosting should be an architectural capability, without requiring the immediate development of multi-user collaboration, authentication or tenancy features.

## 3. Multi-Repository Architecture

A single Cylon host should serve multiple registered repositories concurrently.

Repository context must be explicit in all repository-scoped API and MCP operations. The server must not maintain a mutable global notion of the currently active repository.

Investigate separating the following concepts:

| Concept | Responsibility |
|---|---|
| Workspace | Stable identity of a Cylon project |
| Checkout | Local instance of a repository |
| Worktree | Working copy associated with a branch or execution |
| Client | Machine or installation interacting with Cylon |

A workspace should not be identified solely by its filesystem path.

This separation should accommodate:

- Multiple repositories on one machine.
- Multiple checkouts of the same repository.
- Concurrent Git worktrees.
- Agents operating on different machines.
- External Cylon deployments.

### Filesystem Responsibilities

The Cylon host should not require direct access to repository files.

Operations requiring access to Git or the local filesystem should remain the responsibility of the CLI or another explicitly local component.

This includes knowledge import and export, repository discovery and Git integration.

Existing server-side filesystem dependencies should be identified and reconsidered during the architectural migration.

## 4. Persistent Storage

Cylon should maintain its persistent data within a central application data directory, under the user's home directory for local deployments.

Illustrative structure:

```text
~/.cylon/
├── configuration.json
├── data/
│   ├── registry.db
│   ├── repositories/
│   │   ├── {workspace-id}/
│   │   │   └── cylon.db
│   │   └── {workspace-id}/
│   │       └── cylon.db
│   └── telemetry/
│       ├── telemetry.db
│       ├── spool/
│       └── archive/
└── logs/
```

Retain SQLite as the primary persistence technology.

Consider retaining independent databases per workspace to preserve isolation, portability and independent backup and restoration.

Telemetry should use a dedicated database with a lifecycle independent of application data.

External deployments should use the same storage architecture, with a configurable data directory on the host machine.

The server should be the exclusive owner of its persistence layer. CLI clients should access application data through the API.

## 5. Agent Telemetry

Introduce telemetry collection to provide an observable record of agent executions.

Cylon does not control agent runtimes and should not attempt to become an agent harness.

Instead, harnesses should be able to export telemetry to Cylon using OpenTelemetry Protocol (OTLP).

OpenAI Codex should be the initial supported and validated telemetry source.

Other harnesses should be supported where they expose compatible telemetry capabilities.

### Harness Independence

Complete harness independence is unlikely to be achievable because harnesses differ in their telemetry coverage and event semantics.

Distinguish between:

- Transport and ingestion.
- Raw telemetry persistence.
- Semantic interpretation.
- Execution evaluation.

Transport and ingestion should be harness-agnostic.

Semantic interpretation may require harness-specific mappings where standard OpenTelemetry semantic conventions are insufficient.

Avoid implementing proprietary session file readers or harness-specific extraction mechanisms unless a demonstrated limitation justifies doing so.

### OpenTelemetry Collector

Use the standard OpenTelemetry Collector to receive telemetry.

The Collector should operate as a managed component of the Cylon host.

Investigate using an appropriately minimal Collector distribution supporting the necessary receivers, processors, exporters and persistent buffering capabilities.

The Cylon host should manage Collector configuration, startup, shutdown and health reporting.

The Collector should not require independent user administration.

### Telemetry Signals

OpenTelemetry exposes three principal signal types.

| Signal | Intended use |
|---|---|
| Traces | Hierarchical and timed execution operations |
| Logs | Agent messages, tool calls, results and execution events |
| Metrics | Operational measurements and aggregated statistics |

Agent execution evaluation will likely depend heavily on both logs and traces.

Metrics should be collected selectively where they provide information that cannot be derived efficiently from other signals.

Do not assume that the OpenTelemetry trace signal alone represents a complete agent trajectory.

### Telemetry Configuration

Harnesses must be configured to export telemetry to the Cylon host.

Consider introducing CLI support for configuring known harnesses.

```bash
cylon telemetry setup codex
```

Such configuration should be explicit and should preserve existing user configuration wherever possible.

Enabling sensitive telemetry, including prompts and agent responses, should require user consent.

## 6. Telemetry Ingestion and Persistence

The telemetry subsystem should be isolated from Cylon's transactional application workloads.

A proposed ingestion pipeline is:

```text
Agent harness
    ↓
OTLP
    ↓
OpenTelemetry Collector
    ↓
Durable ingestion buffer
    ↓
Telemetry ingestion worker
    ↓
Raw telemetry persistence
    ↓
Semantic interpretation
    ↓
Execution correlation and evaluation
```

The precise integration between the Collector and the ingestion worker requires investigation.

Prefer established Collector capabilities over implementing a custom OTLP receiver.

### SQLite Ingestion

SQLite should be sufficient for anticipated individual developer and small-team workloads, provided ingestion is designed appropriately.

Consider:

- A dedicated telemetry database.
- A single background writer.
- Batched transactions.
- Prepared statements.
- Write-Ahead Logging.
- Bounded ingestion queues.
- Durable buffering.
- Idempotent ingestion where source identifiers permit it.
- Concurrent read access.
- Controlled indexing.

Avoid performing a separate transaction for every telemetry record.

The ingestion path should be benchmarked using representative agent telemetry before introducing additional database technologies.

### Raw and Derived Data

Preserve original telemetry independently of its interpreted representation, subject to retention policies.

This should allow telemetry to be reprocessed when semantic mappings or interpretation logic change.

Consider separating large payloads from indexed metadata if storage volume or database performance becomes problematic.

Compressed payload storage and content-addressed deduplication are potential optimisations, rather than initial requirements.

### Reliability

OpenTelemetry is not inherently a lossless execution journal.

The telemetry subsystem must accommodate:

- Missing events.
- Duplicate events.
- Out-of-order arrival.
- Incomplete traces.
- Interrupted ingestion.
- Late-arriving telemetry.
- Harness version changes.
- Truncated or unavailable payloads.

Execution evidence should have an explicit completeness or availability state.

The absence of a telemetry record must not automatically be interpreted as evidence that an operation did not occur.

## 7. Execution Correlation

Telemetry should be associated with Cylon work item executions wherever possible.

Distinguish between:

- Work item.
- Execution attempt.
- Harness session.
- Agent trajectory.
- OpenTelemetry trace.
- OpenTelemetry span.

These concepts should not be assumed to have one-to-one relationships.

A single harness session may execute multiple work items, and a work item may involve multiple execution attempts, agents and sessions.

Potential correlation mechanisms include:

- Explicit Cylon execution identifiers.
- Harness conversation or session identifiers.
- Distributed trace context.
- Client identity.
- Registered checkout and worktree paths.
- Execution time boundaries.

Prefer explicit correlation mechanisms over heuristic inference.

Investigate whether supported harnesses propagate distributed trace context through MCP calls.

Unassociated telemetry should remain available temporarily for retrospective correlation.

## 8. Execution Evaluation

Telemetry collection should primarily serve Cylon's execution review capability.

Execution reviews should consider the complete history of a work item, including its execution attempts, agent interactions, tool usage, validation results and independent code review findings.

Execution reviews remain distinct from code reviews.

A code review evaluates the implementation. An execution review evaluates the process through which the implementation was produced.

### Deterministic Analysis

Derive useful execution measurements before involving an evaluation agent.

Potential measurements include:

- Execution duration.
- Token consumption.
- Number of execution attempts.
- Tool invocation frequency.
- Tool failures.
- Repeated file reads.
- Repeated commands.
- Validation failures.
- Context compaction frequency.
- Subagent utilisation.
- User interventions.
- Code review rejection frequency.

These measurements should be treated as indicators rather than definitive assessments of execution quality.

### Agent Interrogation

Provide tools allowing reviewing agents to interrogate execution telemetry progressively.

Potential capabilities include:

```text
get_execution_summary
get_execution_attempts
get_execution_trajectory
get_tool_invocations
get_failed_operations
get_span_details
get_payload
get_execution_metrics
```

Avoid requiring reviewing agents to consume complete execution transcripts unnecessarily.

The reviewing agent should be able to identify relevant events and retrieve additional evidence selectively.

Evaluation findings should contribute towards the improvement of:

- Skills.
- Tools.
- Knowledge discoverability.
- Task decomposition.
- Agent instructions.
- Execution strategies.
- Validation workflows.

Existing governance requirements concerning modifications to Cylon's bundled skills should remain applicable.

## 9. Telemetry Retention

Agent telemetry may generate significant volumes of data, particularly where prompts, tool responses and command output are retained.

Retention should be a first-class responsibility of the telemetry subsystem.

### Data Categories

Different categories of information have different long-term value.

| Category | Proposed retention |
|---|---|
| Execution metadata | Indefinite |
| Derived execution metrics | Indefinite |
| Evaluation findings | Indefinite |
| Detailed execution telemetry | Time-limited |
| Raw payloads | Time-limited |
| Unassociated telemetry | Short-term |

Preserve the learning derived from executions without necessarily retaining all underlying evidence indefinitely.

### Evaluation-Aware Retention

Retention should consider whether an execution is eligible for, or awaiting, an execution review.

Illustrative default policies:

| Condition | Retention |
|---|---|
| Active execution | Protected |
| Routine successful execution | 14 days |
| Failed execution | 30 days |
| Awaiting execution review | Protected up to a configured maximum |
| Reviewed execution | 30 days following review |
| Unassociated telemetry | 7 days |
| Manually pinned execution | Protected |

Where multiple policies apply, their precedence should be deterministic and documented.

Retention should operate on coherent execution trajectories or other appropriate logical groups, rather than arbitrarily deleting individual events.

Shared or overlapping telemetry associations should be considered before deleting underlying evidence.

### Storage Budgets

Time-based retention alone is insufficient.

Introduce configurable soft and hard storage limits.

Illustrative configuration:

```yaml
telemetry:
  enabled: true

  retention:
    defaultDays: 14
    failedExecutionDays: 30
    unassociatedDays: 7
    postReviewDays: 30
    pendingReviewMaxDays: 90

  storage:
    softLimitGb: 5
    hardLimitGb: 10
```

When the soft limit is reached, the subsystem should preferentially remove eligible telemetry.

When the hard limit is reached and insufficient eligible data can be removed, telemetry ingestion should apply backpressure or enter a degraded state.

Protected data must not be silently discarded.

Storage budgets should account for databases, WAL files, ingestion buffers, payload files and archives.

### Physical Storage Reclamation

Deleting SQLite records does not necessarily reduce the physical database size.

Investigate suitable mechanisms for storage reclamation, including:

- Reuse of freed database pages.
- Incremental vacuum.
- Scheduled database maintenance.
- Batched deletion.
- Time-partitioned storage, if justified by measured volumes.

Maintenance operations should not significantly interfere with active ingestion or application functionality.

### Retention Visibility

The UI should provide visibility into:

- Total telemetry storage consumption.
- Configured storage limits.
- Oldest retained telemetry.
- Data eligible for deletion.
- Executions awaiting review.
- Protected and pinned telemetry.
- Dropped or rejected telemetry.
- Retention policy activity.

Users should be able to manually pin, unpin and purge execution telemetry.

Historical execution records should indicate when their supporting telemetry has expired.

## 10. Operational Behaviour

Telemetry collection should be a non-critical subsystem.

If telemetry collection or processing fails, Cylon should continue providing its core functionality.

The host should expose component-level health and diagnostics.

Investigate exposing operational measurements including:

- Ingestion throughput.
- Queue depth.
- Database write latency.
- Storage consumption.
- WAL size.
- Dropped telemetry.
- Collector availability.
- Import failures.
- Unassociated telemetry counts.

Sensitive telemetry should be treated as potentially containing proprietary source code, credentials and confidential information.

Redaction, access controls and privacy considerations require further development before external or shared deployments are exposed beyond trusted environments.

## 11. Areas Requiring Investigation

The following areas should be explored before committing to an implementation design:

1. Reliable cross-platform host lifecycle management without reliance on stale process state.
2. Appropriate process supervision and component isolation.
3. Distribution and configuration of the OpenTelemetry Collector.
4. Actual Codex telemetry coverage, event semantics and payload limitations.
5. Reliable Collector-to-storage integration.
6. Correlation of harness sessions with Cylon executions.
7. Existing OpenTelemetry generative AI semantic conventions.
8. Suitable normalised agent trajectory representations.
9. SQLite ingestion performance under representative workloads.
10. Retention and physical storage reclamation strategies.
11. Migration of existing repository-scoped Cylon databases.
12. Existing server-side dependencies on repository filesystem access.
13. Preservation of branch-specific knowledge isolation in a centralised architecture.
14. Implications of external deployment and distributed clients.

## 12. Suggested Development Direction

Consider separating this initiative into architectural stages.

### Stage 1 — Centralised Host

Introduce the multi-repository host, reliable lifecycle management, central storage and explicit workspace context.

### Stage 2 — Deployment Independence

Separate client and server responsibilities and introduce support for externally hosted instances.

### Stage 3 — Telemetry Feasibility

Validate the actual telemetry emitted by Codex using a controlled collection environment.

### Stage 4 — Telemetry Infrastructure

Integrate managed OpenTelemetry collection, ingestion, persistence and retention.

### Stage 5 — Execution Correlation

Associate telemetry with work items, execution attempts and agent sessions.

### Stage 6 — Execution Evaluation

Expose interrogation capabilities, deterministic metrics and integration with execution review workflows.

These stages are indicative and should be reconsidered after reviewing the existing codebase.

## Expected Outcome

Cylon becomes a centralised service for agent-assisted software engineering, rather than a repository-local application.

A single host provides knowledge, planning, work item management and execution intelligence across multiple projects, while allowing developers and agents to continue using their preferred development environments and execution harnesses.

Telemetry enables Cylon to progressively develop an empirical understanding of agent execution effectiveness, supporting evidence-based improvements to skills, tools and development workflows.