---
name: deploy
description: Build and install Cylon from the current checkout on Linux. Use when the user requests local deployment or an update from source.
---

# Deploy Cylon from source

Use [release installation](../../../../docs/repository-local-use.md#install-from-a-release) for a published release.

1. Check that the worktree is clean and HEAD has a `vMAJOR.MINOR.PATCH` tag.
2. Check that the tag matches the `Version` property in `src/Cylon.Cli/Cylon.Cli.csproj`.
3. Build the archive into a temporary directory with `scripts/package-release.sh linux-x64 DIRECTORY`.
4. Verify the archive and its checksum before changing the running installation.
5. Resolve the current executable with `command -v cylon`.
6. Use `cylon status` to record the current host state.
7. If Cylon is running, run `cylon stop` and verify shutdown before continuing.
8. Install the verified archive with `scripts/install.sh --archive DIRECTORY/cylon-linux-x64.tar.gz`.
9. Check that `cylon` resolves to the installed standalone executable.
10. Read `version.txt` from the installed executable directory to verify the version.
11. Restart Cylon if it was running before deployment.
12. Verify that the final host state matches the original state.

Stop before activation if packaging, verification, or host shutdown fails.
Use the previous executable to restore the host if activation fails and the previous version is still available.
Report the commit, installed version, original and final host states, and any verification failures.
