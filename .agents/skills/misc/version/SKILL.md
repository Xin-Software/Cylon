---
name: version
description: Assess changes since the previous Git version tag, determine the appropriate Semantic Versioning increment, and create an annotated version tag against the latest commit. Use when the user requests a version increment, development milestone, or version tag.
---

# Version

Establish a new version of the current implementation using Git tags and Semantic Versioning (SemVer).

## 1. Establish repository state

- Identify the current branch and HEAD commit.
- Check the working tree status.
- Identify the most recent valid Semantic Versioning tag reachable from HEAD.
- Check whether HEAD already has a version tag.
- Do not proceed if the working tree contains uncommitted changes or HEAD already has a version tag.
- Keep unrelated changes out of the version commit.

Version tags must follow the format `vMAJOR.MINOR.PATCH`.

If no previous version tag exists, use `v0.1.0` as the initial version.

## 2. Assess changes

If a previous version exists, inspect all changes between that version and HEAD.

Review:

- Commit history and commit messages.
- Changed files and directories.
- Implementation differences.
- Public API and contract changes.
- Database schema and migration changes.
- Configuration and deployment changes.
- New, modified, or removed functionality.
- Compatibility with existing consumers.

Do not rely exclusively on commit messages or conventional commit prefixes. Inspect the implementation where necessary to establish the significance of changes.

Assess the cumulative effect of all changes, not individual commits in isolation.

## 3. Determine the version increment

Select the most appropriate increment based on the assessed changes.

### PATCH

Increment PATCH for:

- Bug fixes.
- Internal refactoring without observable behavioural changes.
- Performance improvements.
- Documentation improvements.
- Dependency and maintenance updates.
- Minor improvements to existing functionality that preserve compatibility.

### MINOR

Increment MINOR for:

- New functionality.
- Backwards-compatible API additions.
- Significant improvements to existing functionality.
- New integrations or capabilities.
- Meaningful development milestones.

Reset PATCH to zero.

### MAJOR

Increment MAJOR for:

- Breaking changes to established public contracts.
- Incompatible changes to existing integrations.
- Removal of previously supported functionality.
- Incompatible architectural or data model changes that affect consumers.

Reset MINOR and PATCH to zero.

### Pre-release development

Whilst MAJOR is zero, the implementation is considered unstable.

During this period:

- Use PATCH for fixes, maintenance, and compatible internal improvements.
- Use MINOR for new capabilities, significant milestones, and breaking changes.
- Do not increment MAJOR from zero to one unless the user explicitly establishes that the implementation is ready for its first stable release.

### Decision rules

- Where multiple categories apply, use the highest applicable increment.
- Do not determine the increment from the number of commits.
- Do not inflate the increment based on implementation effort or code volume.
- Assess significance from the perspective of consumers and operators.
- Do not create a new version if there are no changes since the previous version.
- Exercise independent judgement without requesting approval for routine increments.

## 4. Create the version tag

Update the `Version` property in `src/Cylon.Cli/Cylon.Cli.csproj` to the selected version.
Commit that change before creating the tag.
Verify that the commit contains the selected package version.

Before creating the tag:

- Verify that the proposed version is greater than the previous version.
- Verify that the proposed tag does not already exist locally.
- Check for conflicting tags on the configured remote where accessible.
- Verify that HEAD contains the assessed changes and the version update.
- Verify that the working tree remains clean.

Create an annotated Git tag against the assessed HEAD commit.

The annotation must contain:

- The new version number.
- A concise summary of the changes since the previous version.
- Significant additions, improvements, or breaking changes.

Do not:

- Create a lightweight tag.
- Move, overwrite, or delete existing tags.
- Rewrite Git history.
- Create a GitHub release.
- Push the tag to a remote unless explicitly requested.

If a conflicting tag exists, report the conflict rather than silently selecting an alternative version.

## 5. Verify and report

Verify that the new tag references the intended commit.

Report:

- Previous version, if applicable.
- New version.
- Increment type.
- Commit hash.
- Summary of significant changes.
- Rationale for the selected increment.
- Whether the tag has been pushed.

Keep the report concise.

## Git command reference

Inspect repository state:

```bash
git status --porcelain
git branch --show-current
git rev-parse HEAD
git tag --points-at HEAD
```

Inspect reachable version tags:

```bash
git tag --merged HEAD --sort=-version:refname
```

Filter the results to valid Semantic Versioning tags and identify the highest applicable version.

Inspect changes:

```bash
git log <previous-version>..HEAD --oneline
git diff --stat <previous-version> HEAD
git diff <previous-version> HEAD
```

Check remote tags:

```bash
git ls-remote --tags origin
```

Create an annotated tag:

```bash
git tag -a <new-version> <commit-hash> -m "<version-summary>"
```

Verify the tag:

```bash
git rev-parse '<new-version>^{commit}'
git show --no-patch <new-version>
```

Push only when explicitly requested:

```bash
git push origin <new-version>
```
