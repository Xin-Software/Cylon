# Repository-local use and CLI

## Status

Use `cylon init`, `cylon start`, `cylon status`, and `cylon stop` to manage the repository-local API.
Use `cylon work list` while the API runs to list work items.
Add `--status ready` to list only ready items.
The `Cylon.Cli` .NET tool package contains the CLI and the published API with its frontend.
The API exposes optional token-verified readiness and shutdown routes when configured.

## Requirements and platforms

The tool requires the .NET 10 runtime with the ASP.NET Core shared framework.
The package is framework-dependent and does not contain a runtime.
The package does not target one runtime identifier.
Git must be available on the `PATH`.

The tool supports Linux and Windows.
The Linux workflow was tested on 2026-11-09.
The Windows workflow is not tested yet.

## Installation

The package is not published to a public feed.
Build the package from the repository root:

```sh
dotnet pack src/Cylon.Cli/Cylon.Cli.csproj -c Release -o ~/.nupkg
```

The `scripts/repack.sh` script runs the same pack command and copies the package to `~/.nupkg`.

Register the package folder as a NuGet source one time if it is not registered:

```sh
dotnet nuget add source ~/.nupkg --name local-nupkg
```

Install the tool for the current user:

```sh
dotnet tool install --global Cylon.Cli --version 0.1.0 --add-source ~/.nupkg
```

The tool command is `cylon`.
To install a rebuilt package with the same version, uninstall the tool first.
Then remove the `cylon.cli` folder from the NuGet global packages folder, and install again.
The global packages folder is `~/.nuget/packages` by default.

```sh
dotnet tool uninstall --global Cylon.Cli
```

The tool runs outside the Cylon source checkout.
The package contains the API in the `api/` folder beside the CLI.
The API serves the frontend from its published `wwwroot` folder.

## Storage and backup

Plans and work items use `.cylon/work-items.sqlite` in the main checkout.
Each registered worktree stores its knowledge projection in `.cylon/knowledge.sqlite`.
Linked worktrees use the database of their main checkout.
The `.cylon/` folder can contain legacy `config.json`, API state, and the start lock.
The CLI preserves `config.json`, including legacy actor-selection keys and unrelated user properties.
The CLI does not read or pass this file to the API.
Linked worktrees share the legacy file.
The file is not a secret and remains local to the repository.

Create an online backup of the shared database at a new path.

```sh
cylon knowledge backup /path/to/new-backup.sqlite
```

The command uses SQLite online backup and checks the resulting file.
Commit pending knowledge events before removing a worktree.
Keep a separate backup of workspace databases when local review history matters.

Removing the main checkout also removes the database.
Make a backup before you remove or reclone the main checkout.

## Knowledge workspaces

Run `cylon init` to register the current project and named branch.
Run `cylon workspace` to synchronize the branch and obtain its workspace ID.
After you switch branches, repeat this command to select the matching workspace.
Initialize a renamed branch to create its workspace.
The previous workspace remains available under its original branch name.
Separate clones share a named workspace after you link them to the same project.
The host retains reviews and knowledge when you remove a checkout.
Detached worktrees can still access shared plans and work items.

Git stores each immutable CBOR event under `knowledge-events/<sha256>`.
The filename is the SHA-256 hash of the stored bytes.
Parent hashes identify the preceding document events.
Use `git log --diff-filter=A -- knowledge-events/<hash>` to find its introducing commit.

Concept writes commit the document and pending event together.
The pre-commit hook validates the event graph and stages pending events for the current workspace.
The post-commit and post-merge hooks synchronize committed events with the host.
Each synchronization preserves pending events and events from other linked clones.
The local client exports events and reads referenced source files from the committed Git tree.
The central host indexes those source files for later searches.
The hook checks the branch and commit during export and staging.
It locks the Git index while it validates staged events.
A separate process can still change HEAD without taking that lock.
Do not change branches or commits while a knowledge hook runs.
If the hook reports a change, inspect the index and run the hook again.

A Git merge can succeed while a document has multiple leaves.
The hook reports the conflicted document ID.
The API exposes the common document state and rejects ordinary writes to that document.
Choose a version after inspecting both changes.
Pass the selected leaf hash.

```sh
cylon knowledge resolve <chosen-leaf>
git commit --allow-empty -m "Resolve knowledge document fork"
```

The resolution event joins the leaves and preserves moved-reference aliases.
Other worktrees can merge the resolution and resume editing.

Initialization refreshes the installed Cylon hooks.
Git needs configured hook support when Cylon hooks must run alongside custom hooks.
Rerun `cylon init` after moving or upgrading the packaged CLI.

## Migrate an existing corpus

Use the updated packaged CLI in the registered main worktree.
Run an isolated rehearsal before switching a shared installation.
Create an online backup with `cylon knowledge backup`.
Copy this backup to `.cylon/work-items.sqlite` in a separate clone.
Use the following commands there.

```sh
cylon init
cylon knowledge migrate
git commit --allow-empty -m "Record verified knowledge baseline"
cylon knowledge verify
```

Migration reports document, relationship, and local review counts.
Compare the printed fingerprint and retain the reported recovery backup.
Seed events preserve current revisions, relationships, evidence, and aliases.
Earlier revisions and audit history stay in the recovery backup.
Migration restores local knowledge reviews in the main workspace.
The workspace rebuilds source projections, search indexes, and embedding jobs.

Run the following command after independent review and verification.

```sh
cylon knowledge cutover
```

Cutover checks committed events, the projection, local reviews, and the recovery backup before removing legacy knowledge tables.
Plans and work items continue using the shared database.
For production cutover, coordinate downtime for the legacy API and start the updated package after verification.
If verification fails, retain the original database and investigate the reported difference.
To check recovery, restore the retained backup into another isolated clone and repeat migration.
Restoring the whole shared backup also restores plans and work items to their backup state.

## Security limits

The API listens only on the IPv4 loopback address.
The API has no caller authentication.
All processes on the local machine can send requests to the API.
The random control token protects only the health and shutdown routes.
It does not authenticate work-item callers.
Each API serves one repository for one OS user.
Multi-user access and OS service management are out of scope.

## Repository scope

Cylon manages work for a Git repository.
One repository has one shared work database and one running local API.
Each knowledge request selects one registered worktree through that API.
The API is local to the machine and uses loopback HTTP.

Linked worktrees share repository identity even when their working directories and branches differ.
Separate clones are separate local repositories, even when they have the same remote.
Git shares durable knowledge events across clones.
Plans, reviews, and local indexes stay on their machine.

The database contains project work and audit history.
It lives in `.cylon/` in the main checkout.
The `init` command adds `/.cylon/` to the repository's local Git exclude file.
Git must not track the database or its SQLite sidecar files.
The `init` command checks that Git ignores the database and sidecars.
Agents in linked worktrees access the database through the API.
Removing the main checkout also removes the database.
See [Storage and backup](#storage-and-backup) for the backup procedure.

The API has no caller authentication.
Other processes on the local machine can access it.
The control token manages lifecycle only and does not authenticate work-item callers.
See [Local work item HTTP API](local-work-item-api.md) for the current security boundary.

## Command status

The installed tool starts the API from the `api/` folder in the tool package.
A CLI build from source copies the API build output to the `api/` folder beside the CLI.
The API control routes are implemented when `Cylon:Api:ControlToken` is non-empty.

```sh
# From any worktree of the repository:
cylon init
cylon start
cylon status
cylon stop
```

`cylon init` resolves the main checkout from the current directory or linked worktree.
It creates or validates the shared work database.
It binds the current knowledge workspace to its named branch.
It replays committed knowledge events and installs the Git hooks.
Repeated initialization preserves existing work and audit history.
The command reports an incompatible or invalid database rather than replacing it.
Initialization does not create, select, or report an actor.
It preserves existing actors and audit history.
Starting the API does not create or select an actor.

### Set up agents

Run `cylon init` from any directory inside the worktree.
The installed CLI supplies application skills under `.agents/skills/cylon/` at that worktree’s root.
It supplies knowledge workflow skills under `.agents/skills/knowledge/`.
On upgrade, setup removes the old Cylon copy of `knowledge-review` when its content matches a known baseline.
If it detects local edits to that copy, setup reports a conflict.

Setup uses local release assets and works offline.
Use `cylon init --with-extra-skills` to include engineering and productivity skills.
Later runs remember this selection in `.agents/cylon-install.json`.
Commit that manifest with the installed skills and repository instructions.
Different worktrees can select different groups.
A nested invocation reports a previous installation at that location and preserves its files.

Setup creates a root `CODING_STANDARDS.md` from a starter template when the file is absent.
Later runs preserve the repository’s version.

Setup creates a root `GLOSSARY.md` when the worktree has neither a root glossary nor a glossary map.
The starter glossary includes commented examples.
Later runs preserve existing glossaries and maps.

Setup creates `AGENTS.md` when neither root instruction file exists.
It updates existing `AGENTS.md` and `CLAUDE.md` files between the Cylon comment markers.
A standalone `@AGENTS.md` or `@CLAUDE.md` selects the included file.
The include also accepts the prefixes `./` and `/` after the at sign.
Both files must exist for includes. Mutual includes cause a conflict.
The CLI preserves text outside the managed section, including UTF-8 byte-order marks and line endings.
The section describes agreement, execution, independent review, knowledge retrieval, and human documentation.

The CLI reports conflicting instructions with their location.
It detects `docs/agents/issue-tracker.md` under the upstream `## Agent skills` heading.
It also detects active lines starting with “Use GitHub Issues”, “Use GitLab Issues”, “Use Linear”, or “Use Jira”.
The pattern accepts “as the issue tracker”, “as our source of truth”, or “for work items”, including “all work items”.
It also accepts “for issue tracking”. Articles and bullet prefixes are optional. Letter case does not affect detection.
Fenced examples remain intact. Reconcile the reported instruction before rerunning setup.

The manifest tracks each installed asset and each managed section by SHA-256.
Initialization recognizes historical package content dating from the first bundled installer.
It restores missing assets and upgrades unchanged assets. It reports local-only edits and preserves them.
It removes retired assets when they still match the recorded baseline.
A concurrent local and release change requires manual resolution.
Unknown preexisting content, unsafe destination links, invalid manifests, and damaged markers also stop agent setup.

Keep a copy of the reported customization.
Move the conflicting asset aside or move custom instructions outside the markers.
Restore or remove the conflicting section, then rerun the same initialization command.
Reconcile the saved customization after setup.
The installer checks destinations before writing agent files and publishes the manifest last.
After an interruption, rerun the same command. Matching files and their timestamps stay intact.
The database can already be ready when agent setup reports a failure.

### Start the API

`cylon start` launches one detached API for the repository and current OS user.
It resolves the shared database from the main checkout.
Linked worktrees reuse the shared work database and API address.
The API binds an OS-assigned IPv4 loopback port.
The CLI discovers the address through a startup file.
It reports success only after token-protected health succeeds.
The Linux API process creates a new session before it binds.
The Windows API process starts without a console window.
The `.cylon/api-state.json` file records the PID, process start time, process namespace, address, and random control token.
Pending state records the startup filename so a later start can recover a live API's published address.
An exclusive file lock serializes concurrent start commands.
The CLI reuses an API when its token-protected health check succeeds.
`cylon status` does not inspect process IDs or remove state.
It preserves state when health cannot be checked.
`cylon start` removes state only when process identity is verifiable in the recorded process namespace and the process has exited.
It preserves unverifiable state and refuses to start another API.
The control token manages lifecycle only. It does not authenticate work-item callers.

## Legacy actor compatibility

Human and agent requests need neither actor provisioning nor actor selection.
Audited business writes require root `attribution` with lowercase `human` or `agent` and an optional nonblank label.
These unverified claims grant no permissions.
Human and agent callers have the same application permissions.
The API does not infer a caller kind from a browser or `X-Cylon-Client`.
Agent execution starts require supplied provider and model snapshots, not profile defaults.
Every unsafe business request requires JSON and exactly one Origin matching the API scheme, host, and effective port.
Caller claims and client labels do not replace that Origin check.
Existing-record writes retain their ETag checks.
Existing-plan writes also require `expectedRevision`.
See the [caller attribution contract](caller-attribution-contract.md) for payloads and errors.

The API returns `410 actor_api_retired` for human provisioning and browser selection routes.
These routes do not change actor records or repository configuration.
Unsafe retired routes still require JSON and a matching Origin before they return 410.
`GET /api/work-actors/{id}` remains available for historical actor reads.
API business writes use caller-supplied attribution and do not require configured actors.
The API ignores `Cylon:Api:BrowserActorId`, `Cylon:Api:AgentActorId`, and repository actor selections.
The CLI leaves existing actor selections in `config.json` unchanged.
`cylon init` does not provision or select actors.
No CLI command bootstraps an actor.

`cylon status` reports whether the repository is initialized and whether its recorded API passes token-protected health.
It does not inspect process IDs or remove API state.
If the repository is not initialized, the command reports an error without creating a database.
If no API state exists, the command reports that no API instance is registered.
If the health check fails, the command reports an error and preserves state because the API may be unreachable.
It shares the start lock while it reads API state.

`cylon stop` reports an error if the repository is not initialized.
If the API is already stopped, the command succeeds and preserves the database.
Before shutdown, the command verifies process identity and token-protected health.
It requests graceful shutdown through the token-protected API control route.
The request includes the control token and JSON content type.
The command waits up to five seconds and never force-kills a process.
It reports an error and preserves state if shutdown times out or ownership is uncertain.
It removes stale state only after confirming process exit or a changed process start time.
The command shares the start lock with `start` and `status`.

All implemented commands identify the repository through Git.
They reject calls outside a Git working tree.
Control routes require the matching control token and do not require `X-Cylon-Client`.
Multi-user access and OS service management are out of scope.

## Current behavior

Today, the API can run directly with `dotnet run`.
Its configured database path is relative to the process working directory.
The API does not discover a repository by itself.
The CLI coordinates API startup and linked worktrees.

The CLI `init` command uses SQLite persistence to create new databases and upgrade supported schemas.
The CLI `start` command launches the bundled API companion against that database.
See [Local work item HTTP API](local-work-item-api.md) for the current run command and configuration.
