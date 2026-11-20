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

Make each stage display progress and one focused instruction.
Use hidden input for secrets and avoid printing or logging values.
Ask before irreversible actions.
Write only to the destinations the user approved.
Avoid overwriting existing configuration without confirmation.
Keep file permissions restrictive when storing secrets.
Prefer supported provider tools for secret storage.

Check shell syntax and trace each input to its destination.
Run static checks available in the repository.
Do not run an interactive wizard on the user's behalf.
Tell the user how to run it and what it changes.
