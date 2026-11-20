---
name: wizard
description: "Design a guided manual procedure for steps that only a human can perform."
---

# Manual wizard

Use this process for manual setup, credentials, or irreversible transitions.
Do not use it to bypass the user's permission or the repository's security rules.
Inspect existing configuration and official instructions before proposing steps.

List each stage, its inputs, its output destination, and whether each value is secret.
Confirm the procedure with the user before authoring an interactive script.
Use accurate, current instructions for each external interface.
Do not invent dashboard paths.
Do not ask the user to disclose secrets to the agent.

Use [template.sh](template.sh) as a starting point for the approved procedure.
Replace its example stages and set the stage count.
The template supports progress, confirmation, public input, and optional public-value persistence.
Persistence requires Python 3 and creates files atomically without replacing an existing destination.
It does not capture secrets or update existing configuration.
For secrets, instruct the human to use the provider's approved interface directly.
Do not invent secret-handling code or send secret values through the agent.

Make each stage display progress and one focused instruction.
Do not print or log secret values.
Ask before irreversible actions.
Write only to the destinations the user approved.
Avoid overwriting existing configuration without confirmation.
Keep file permissions restrictive when storing secrets.
Prefer supported provider tools for secret storage.

Check shell syntax and trace each input to its destination.
Run static checks available in the repository.
Do not run an interactive wizard on the user's behalf.
Tell the user how to run it and what it changes.
