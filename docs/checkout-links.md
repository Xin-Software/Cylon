# Link project checkouts

Cylon links Git checkouts to a project. Linked worktrees share project records, plans, and work items.

Run `cylon project list` to see registered projects.
Run `cylon project current` inside a checkout to see its project ID.

Run `cylon project checkouts <project-id>` to see the checkouts linked to a project.

## Link another clone

Run this command inside the clone:

```sh
cylon project link <project-id>
```

Use the ID from `cylon project list`.

## Move a checkout

Run this command inside the moved checkout:

```sh
cylon project relink <project-id> <old-common-directory>
```

Replace `<old-common-directory>` with the checkout's Git common directory from before the move, as printed by `cylon project checkout` (see [Check a checkout path](#check-a-checkout-path)). For a standard clone, this is the old location's `.git` directory.

## Check a checkout path

Run `cylon project checkout` inside a checkout to print its Git common directory.
Linked Git worktrees use the same directory.

## Unregister a project

Run this command inside a linked checkout:

```sh
cylon project unregister
```

This command removes the project registration and its checkout links.
It keeps the stored project data.
