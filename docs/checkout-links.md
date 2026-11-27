# Checkout links

The client resolves the Git common directory in the current working tree.
Run `cylon project checkout` to print this directory.
Linked worktrees report the same directory.
Separate clones report different directories.

The host API stores explicit links between common directories and projects.
`POST /api/projects/{id}/checkouts` creates a link.
The request includes `commonDirectory` and caller `attribution`.
`GET /api/projects/checkouts?commonDirectory=...` resolves a link.
The host does not inspect repository files.
A client can link a moved checkout by sending its new common directory.
The old link remains stored.

Project-scoped work storage and CLI registration require further integration.
Checkout availability and removal also require further integration.
