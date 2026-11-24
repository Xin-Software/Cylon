# Live model routing probes

These results apply to Codex CLI 0.171.0 and GitHub Copilot CLI 1.0.114.
Both sessions ran from a temporary directory outside the repository.
The requested subagents only had to answer `1+1` without tools.
The probes made no repository changes.

## Codex CLI

The probe used `codex exec --json --ephemeral` with the read-only sandbox.
The parent requested the native spawn tool with `gpt-5.6-luna` and `cylon-routing-invalid-model`.

The parent reported that the first spawn returned a task name and the child answered `2`.
It reported that the second request failed with an unknown-model error before a child started.
The JSONL stream contained the parent report and turn events.
It did not expose either spawn result as a structured event.
These observations establish what the parent reported, with no independent model evidence in this stream.

Treat the actual model as unknown for this surface when no child-specific evidence is available.
The probe did not establish a pre-work confirmation signal for strict model enforcement.

## GitHub Copilot CLI

The probe used non-interactive JSONL output and exposed only the native `task` tool.
The parent used `claude-sonnet-5.5`.
It passed each requested model through the structured task arguments.

| Requested model | Task result | First dispatched model |
| --- | --- | --- |
| `gpt-5.6-sol` | Success, answer `2` | `gpt-5.6-sol` |
| `cylon-routing-invalid-model` | Success, answer `2` | `claude-sonnet-5.5` |

The requested model appeared in `tool.execution_start.arguments.model`, before the child started.
The invalid request substituted the parent model without failing the task.
The `model` field in `subagent.started`, `subagent.configured`, and `subagent.completed` repeated the invalid request.
These fields do not confirm the actual model.

The child `model.call_start.model` showed the selected model when the first call started.
The child `assistant.message.model` showed the same value after the response.
Both use `parentToolCallId` to link to the task call.
The `subagent.completed.firstDispatchedModel` field also showed the selected model at completion.

The JSONL stream exposes the mismatch to its reader during execution and at completion.
The task result delivered to the parent contained the answer without structured model evidence.
The probe did not establish a way for the parent to inspect the JSONL signal before the child starts work.
Strict model enforcement therefore lacks a verified pre-work confirmation mechanism for this surface.

## Verification limits

These results cover only the tested non-interactive CLI surfaces.
They do not establish what other client versions or integrations expose.
Claude Code live probes are deferred under the Plan.
