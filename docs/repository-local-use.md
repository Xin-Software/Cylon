# Use Cylon locally

Cylon runs a local host for your user account.
The host serves the web interface and API.

Install Cylon by following the [Get started guide](../README.md#get-started).
Git must be available on your `PATH`.

## Start and check Cylon

```sh
cylon start
cylon status
```

Cylon starts the host when you run `cylon init` in a worktree.
Outside a repository, run `cylon status` to check the host.
Run `cylon start` outside a repository to start the host.

Run `cylon stop` to stop the host.
Run `cylon start` to start it again.

## Add a project checkout

Use a named Git branch or worktree for your project.
Run `cylon init` from that checkout.

```sh
cd path/to/your/worktree
cylon init
```

Cylon registers the checkout.
It prepares the checkout's knowledge workspace.
It installs project guidance and Git hooks.

Run `cylon work list` to see the project's work items.
Add `--status ready` to see work that is ready to start.

## Link checkouts

Cylon shares project plans and work items across linked checkouts.
Run `cylon project list` to see registered projects.

Run `cylon project current` inside a checkout to see its project.
Run `cylon project checkouts <project-id>` to see linked checkouts.

Use `cylon project link <project-id>` to link another clone.
After you move a checkout, run `cylon project relink <project-id> <old-common-directory>` from its new location.

See [Checkout links](checkout-links.md) for more detail.

## Find Cylon data

Cylon stores host data under `~/.cylon` by default.
Set `CYLON_HOME` before startup to use another data directory.

Removing a checkout does not remove its project records.
Keep a backup of the host data directory if those records matter.

See [Host troubleshooting](host-ownership.md) if Cylon cannot start or connect to its API.
