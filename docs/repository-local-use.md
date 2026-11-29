# Local host and CLI

## Overview

Cylon runs one local host for an OS user.
The host manages a central API that serves registered projects.
Run `cylon init` in a Git worktree to register its checkout and branch workspace.
Run `cylon work list` to list its project work items.
Add `--status ready` to list ready items.
The `Cylon.Cli` package contains the CLI and the API with its frontend.

## Requirements and platforms

The tool requires the .NET 10 runtime with the ASP.NET Core shared framework.
The package is framework-dependent and does not contain a runtime.
The package does not target one runtime identifier.
Git must be available on the `PATH`.

The tool supports Linux and Windows.
The Linux workflow was tested on 2026-11-09.
The Windows workflow is not tested yet.

## Installation

Each push to `main` builds the `Cylon.Cli` NuGet package in GitHub Actions.
Open the **Package Cylon CLI** run and download the **Cylon.Cli** artifact.
Extract the `.nupkg` file to `~/.nupkg` for local installation.

To build locally on Linux, run these commands from the repository root.

```sh
scripts/prepare-collector.sh
scripts/local-deploy.sh
```

Register the package folder as a NuGet source one time if it is not registered:

```sh
dotnet nuget add source ~/.nupkg --name local-nupkg
```

Install the tool for the current user.
Replace `VERSION` with the version in the package filename.

```sh
dotnet tool install --global Cylon.Cli --version VERSION --add-source ~/.nupkg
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

## Host lifecycle

```sh
cylon start
cylon status
cylon stop
```

These commands work outside a Git checkout.
Start launches the host and its API, or uses the running host.
Status reports host, API, and telemetry state.
Stop requests host shutdown and stops its managed services.
The host supervises its API and attempts recovery after an unexpected exit.

The API listens on `http://127.0.0.1:5280` by default.
Set `CYLON_API_PORT` before host startup to change the port.
Use `cylon service stop api` or `cylon service restart api` to control the API.
See [Host ownership](host-ownership.md) for host discovery and recovery details.

## Projects and checkouts

Run `cylon init` inside a named branch of a Git worktree.
It registers the checkout, creates its branch workspace, installs hooks, and synchronizes knowledge.
It also installs the agent files described below.
Repeated initialization uses the existing project and workspace.

Run `cylon project list` to see projects and their checkout links.
Run `cylon project current` inside a checkout to see its project ID and Git common directory.
Run `cylon project checkout` to print that common directory.
Linked Git worktrees share the same common directory and project link.

To link another clone to an existing project, run `cylon project link <project-id>` inside that clone.
Run `cylon project checkouts <project-id>` to list its linked checkouts.
After moving a checkout, run `cylon project relink <project-id> <old-common-directory>` from the new location.
Run `cylon project unregister` inside a checkout to unregister its project.

Work item and plan HTTP requests select a project with `X-Cylon-Project`.
See [Local work item HTTP API](local-work-item-api.md) for request details.

## Storage

The host stores API data under `~/.cylon/api` by default.
Set `CYLON_HOME` before host startup to change the data root.
The host control directory remains `~/.cylon` even when `CYLON_HOME` changes.
The project registry, project databases, and branch workspace databases reside under the API data directory.
Removing a checkout does not remove those central records.
Keep backups of the host data directory when its records matter.

The legacy `cylon knowledge backup`, `migrate`, `verify`, and `cutover` commands target repository-local databases.
They do not back up or migrate the central host data.

## Knowledge workspaces

Run `cylon workspace` after switching branches to synchronize the matching workspace.
Initialize a renamed branch to create its workspace.
The previous workspace remains available under its original branch name.
Separate clones share a named workspace after you link them to the same project.
The host retains reviews and knowledge when you remove a checkout.

Git stores each immutable CBOR event under `knowledge-events/<sha256>`.
The filename is the SHA-256 hash of the stored bytes.
Parent hashes identify the preceding document events.
Use `git log --diff-filter=A -- knowledge-events/<hash>` to find its introducing commit.

Concept writes commit the document and pending event together.
The pre-commit hook validates the event graph and stages pending events for the current workspace.
The post-commit and post-merge hooks synchronize committed events with the host.
Git must find the `cylon` command on its `PATH` when these hooks run.
After upgrading to a version that uses this command, run `cylon init` once in each existing checkout.
Later tool updates do not require initialization to refresh the command path.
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

## Security limits

The API accepts HTTP connections on loopback only.
The API has no caller authentication.
Other local processes can access it.
The control token protects lifecycle routes and does not authenticate business requests.
Unsafe business requests require a matching Origin and JSON content.
See [Local work item HTTP API](local-work-item-api.md) for the security boundary.

## Caller attribution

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
