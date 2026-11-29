---
name: deploy
description: Package and deploy the current version of Cylon as a globally installed .NET tool, preserving the previous running state of the service. Use when the user requests a deployment, local installation, or update of Cylon.
---

# Deploy

Deploy the current implementation of Cylon to the local environment.

## 1. Verify repository state

- Identify the current HEAD commit.
- Verify that the working tree is clean.
- Verify that HEAD has a valid Semantic Versioning tag in the format `vMAJOR.MINOR.PATCH`.
- Verify that `./scripts/local-deploy.sh` exists.

If the working tree contains uncommitted changes, abort the deployment and report the reason.

If HEAD does not have a valid version tag, prompt the user to invoke the `version` skill before proceeding.

Do not independently create or increment a version as part of deployment.

## 2. Package

Execute the packaging script from the repository root:

```bash
./scripts/local-deploy.sh
```

Verify that:

- The script completes successfully.
- The expected NuGet package is produced.
- The package version corresponds to the version tag on HEAD.

If packaging fails, abort the deployment. Do not stop the running instance or modify the installed tool.

## 3. Establish runtime state

Determine whether a Cylon instance is currently running.

Use the supported Cylon lifecycle commands to establish its state.

Record the initial runtime state as either:

- Running.
- Stopped.

If the runtime state cannot be reliably determined, abort the deployment.

Do not infer that an instance is stopped solely from a failed command.

Record the currently installed version of `Cylon.Cli` to support diagnostics and recovery.

## 4. Stop the running instance

If Cylon was running, execute:

```bash
cylon stop
```

Verify that the instance has stopped before proceeding.

If the instance cannot be stopped, abort the deployment.

Do not forcibly terminate processes, remove state files, or attempt to repair runtime state.

If Cylon was not running, skip this step.

## 5. Update the installed tool

Execute:

```bash
dotnet tool update -g Cylon.Cli
```

Verify that:

- The update completes successfully.
- The globally installed tool version matches the intended deployment version.

Inspect installed global tools using:

```bash
dotnet tool list -g
```

Do not consider a successful command exit sufficient evidence that the intended version was installed.

If the update fails or the installed version does not match the intended version, report the failure and follow the recovery procedure.

## 6. Restore runtime state

If Cylon was running before deployment, execute:

```bash
cylon start
```

Verify that Cylon starts successfully and is running.

If Cylon was stopped before deployment, leave it stopped.

Deployment must preserve the original runtime state.

## 7. Failure and recovery

If deployment fails after stopping a running instance:

- Determine which version of `Cylon.Cli` is currently installed.
- Determine whether it is safe to restore the previously running instance.
- Attempt to restart Cylon if the previously installed version remains intact.
- Verify the resulting runtime state.

If safe recovery cannot be established, report the failure and request user intervention.

Do not:

- Automatically downgrade the installed tool.
- Delete or modify application data.
- Modify database files.
- Forcefully terminate processes.
- Retry indefinitely.
- Report a successful deployment when any verification has failed.

## 8. Report

Provide a concise deployment report containing:

- Git commit hash.
- Deployment version.
- Previous installed version.
- Current installed version.
- Packaging result.
- Tool update result.
- Initial runtime state.
- Final runtime state.
- Any failures or recovery actions.

A deployment is successful only when the intended version is installed and the original runtime state has been restored.