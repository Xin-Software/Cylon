# Proposed repository setup contract

One invocation of the installed Cylon CLI configures a Git worktree for agents.
The command runs unattended, offline, with the Cylon release assets.
It needs neither a running API nor an agent session.
The [catalog](skill-catalog-design.md) defines the files and licenses to package.

## Commands and destinations

| Invocation | Proposed result |
|---|---|
| First `cylon init` | Install five core skills under `.agents/skills/cylon/`. |
| `cylon init --with-extra-skills` | Also install eleven engineering and seven productivity skills under their respective group directories. |
| Later `cylon init` | Refresh the recorded groups. Keep extras enabled after explicit installation. |
| Invocation below a worktree root | Place skills, instructions, and installation metadata at that worktree root. |
| Invocation inside a linked Git worktree | Use that checkout for agent files. Keep existing shared database and branch-specific knowledge behavior. |
| Invocation outside Git | Return a failure before creating files. |

Use the existing Git root discovery. Preserve the existing database, workspace, and hook initialization responsibilities.
Older releases installed skills below the invocation directory. Leave historical nested installations in place.
When invoked there, report the nested skill directory and the new destination.
A root invocation need only inspect its own destinations.

The current CLI passes its working directory directly to the skill installer.
Its installer skips existing files. These proposals change both behaviors.
The main-workspace concept `concept:architecture/repository-local-cli`, revision 3, describes the current implementation.
[CLI entry point](../src/Cylon.Cli/Program.cs) · [Repository initializer](../src/Cylon.Cli/RepositoryInitializer.cs) · [Skill installer](../src/Cylon.Cli/SkillInstaller.cs)

## Agent instructions

| Existing root files | Write destination |
|---|---|
| Neither file | Create `AGENTS.md`. |
| Only `AGENTS.md` | Append or refresh its Cylon section. |
| Only `CLAUDE.md` | Append or refresh its Cylon section there. |
| Both files | Maintain one Cylon section in each independent file. |
| Either file includes the other | Recognize a standalone root-relative or sibling `@AGENTS.md` or `@CLAUDE.md` include. Write the section in the included file only. |

For a missing include target or mutual includes, report the conflicting paths and stop.
Preserve text outside the section, including repository instructions, line endings, and any byte-order mark.
Use UTF-8 for new files. Report unsupported encodings before writing.
Bound each section with `<!-- cylon:begin -->` and `<!-- cylon:end -->` on separate lines.
Report duplicate, unpaired, or reversed markers as conflicts.

The section links to installed Cylon skills using worktree-relative paths from the instruction file.
It directs simple questions to a direct answer.
It directs scoped implementation through plan agreement, linked work items, assigned executions, independent review, and recovery.
It identifies Cylon knowledge as the source for agent guidance. It places human documentation under `docs/`.
Core guidance works independently. Extra guidance identifies optional methods and preserves explicit invocation rules.
The [workflow design](skill-workflow-design.md) defines these handoffs.

Preserve repository conventions for builds, tests, terminology, glossary layout, and architecture decisions.
Leave legacy domain files, `.scratch/`, and upstream tracker documents in place.
Detect the pinned upstream agent-skills section through its active tracker guidance link in either instruction file.
Report the section, path, and line for removal or reconciliation before writing any agent files.
Report other explicit tracker assignments matching documented, tested conflict patterns. Publish those patterns in the human guide.
Arbitrary prose can require human interpretation. Leave unrecognized instructions intact.
Setup does not create remote labels, inspect credentials, rename domain files, or start an execution.
The [setup mapping](skill-setup-mapping.md) identifies the upstream inputs, actions, and consumers.

## Upgrade rules

Store the selected groups and installed SHA-256 baselines in `.agents/cylon-install.json` alongside the managed files.
Use relative paths and a manifest format version. Track instruction sections independently from surrounding text.
Hash text with normalized line endings. Preserve existing end-of-line conventions when applying text updates.
Use byte hashes for other assets. Package the target baselines with the CLI.
Reject malformed manifests, unsupported formats, or paths outside the declared installation destinations.

| Destination state | Result |
|---|---|
| Missing required asset | Install the packaged asset. Report its path as installed. |
| Current content matches release | Adopt or retain the target baseline. Leave the file untouched. |
| Current content matches the recorded baseline | Apply the release change. Report its path as updated. |
| Only local content changed | Preserve it. Keep its old baseline. Report its path as locally edited. |
| Local and release content both changed | Preserve local content. Report the path as a conflict and return failure. |
| Existing asset without a manifest | Adopt a match against a packaged current or historical baseline. Upgrade historical matches. Treat unknown content as a conflict. |
| Unmanaged instructions without markers | Append the section after conflict checks. Never claim ownership of the whole file. |
| Edited marked section without a recognized baseline | Preserve the section. Report a conflict. |
| Release removes a previously managed asset | Remove it only when its content matches the baseline. Report edited retired assets as conflicts. |

Historical baselines cover Cylon releases supported for automatic upgrade. Unknown versions follow the unmanaged file rule.
For manifest-free installs, select core by default. Detect prior extras through a recognized historical or current optional skill.
An unrelated optional directory alone cannot select extra groups.
Keep unknown files outside the manifest untouched. Never scan upstream repositories during installation.
To resolve a content conflict, move the local customization aside, rerun initialization, then reconcile the customization.
For a section conflict, preserve custom text outside the markers before restoring or removing the conflicting section.

## Failure handling and delivery checks

Inspect destinations before writing agent files. Reject symbolic links and reparse points in destination paths, including final files.
Check broken links too. Report the offending path without traversing it.
Serialize concurrent setup in each worktree. Recheck destination identity and expected content before replacement.
Write each changed file atomically. Publish the manifest last.
After interruption, recognize files already matching the target and resume remaining writes.
A rerun must preserve any user changes made after interruption.
Existing Cylon database initialization can complete independently. Report which phase failed.

Report the worktree, selected groups, and installed, updated, removed, preserved, or conflicting paths.
Return zero for completed setup, including preserved local-only edits.
Return nonzero for conflicts, unsafe destinations, or incomplete setup.
A clean rerun reports no changes and leaves files and manifest timestamps intact.

Verify both modes from a locally installed release with network access disabled.
Compare installed files, notices, relative links, and discovery metadata against the approved catalog.
Exercise every instruction-file combination, each upgrade row, nested calls, and independent linked worktrees.
Test link rejection with an external sentinel. Verify its bytes after failure.
Interrupt an upgrade after one replacement. Verify that retry reaches the same final tree as uninterrupted setup.
Run two initializations concurrently. Verify one consistent manifest and complete asset tree.
Finally, exercise the generated plan-to-review workflow in a disposable repository.
