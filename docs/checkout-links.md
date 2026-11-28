# Checkout links

The client resolves the Git common directory in the current working tree.
Run `cylon project checkout` to print this directory.
Linked worktrees report the same directory.
Separate clones report different directories.

Run `cylon project link <project-id>` to link the current checkout explicitly.
Run `cylon project current` to find its project.
Run `cylon project checkouts <project-id>` to list links and their availability.
The client checks availability on its local filesystem.
The host does not inspect repository files.

After moving a checkout, run `cylon project relink <project-id> <old-common-directory>` from its new location.
This command replaces the old link with the new Git common directory.
The command rejects a path linked to another project.

The host API stores links between common directories and projects.
`POST /api/projects/{id}/checkouts` creates a link.
`PUT /api/projects/{id}/checkouts` moves a link.
`GET /api/projects/{id}/checkouts` lists stored links.
`GET /api/projects/checkouts?commonDirectory=...` resolves a link.
Write requests include caller attribution.

The shared host stores each project's plans and work items in a separate database.
Run `cylon init` on a named branch to register an unlinked checkout or reuse its existing project.
The command initializes the branch's Knowledge workspace and synchronizes committed Knowledge events.
