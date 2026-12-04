# Develop and release Cylon

Push development changes to `dev`.
GitHub Actions runs the solution tests.
It builds and smoke-tests Linux x64, Linux ARM64, and Windows x64 release archives on matching runners.
The smoke tests check installation, upgrade, API responses, native SQLite, and Collector startup.
The ARM64 runner provides CI coverage. Record Raspberry Pi hardware validation in the issue after it runs.
The workflow uploads these archives as artifacts.

To release, update `Version` in `src/Cylon.Cli/Cylon.Cli.csproj` on `dev`.
Use a `MAJOR.MINOR.PATCH` version without leading zeros.
Choose a version greater than all existing version tags.
Open a pull request from `dev` into `main`.
The pull request runs the tests, package checks, and version validation.

Protect `main` with a ruleset that requires a pull request.
Require these checks before a merge:

- `Solution tests`
- `Release version`
- `Package (linux-x64)`
- `Package (linux-arm64)`
- `Package (win-x64)`

Require the branch to be current before merging.
Restrict direct pushes and bypass permissions.
Repository administrators must configure these rules in GitHub.

After a merge, the workflow repeats the checks on the `main` commit.
When all checks pass, it creates an annotated version tag.
It checks all three archive checksums and publishes a GitHub Release.
The release contains the archives, checksums, and installers.
A failed check prevents the release job from running.
The release job has repository contents write permission.

## Recover a failed release

Inspect the failed workflow run before retrying it.
Fix a failed test or package build on `dev`.
Merge a corrected version through another pull request.

If publication failed after tag creation, check the tag and release in GitHub.
The tag must point to the exact commit from the failed run.
If no release exists, rerun the failed workflow jobs.
The workflow accepts an existing annotated tag only on that commit.
If a release already exists, inspect its assets and checksums before taking action.
The workflow will not overwrite an existing release.
Do not move an existing tag to another commit.

Keep `dev` current with `main` after a release.
This prevents the next pull request from reverting release changes.

Release jobs wait in a shared queue.
GitHub permits up to 100 pending jobs in this queue.
Check the Actions page for canceled jobs if the queue fills.
Release jobs can finish in a different order from their merges.
An older version does not replace a newer version as the latest release.
