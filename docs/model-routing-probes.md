# Live model routing probes

These results apply to Codex CLI 0.171.0 and GitHub Copilot CLI 1.0.114.
Both sessions ran from a temporary directory outside the repository.
The requested subagents only had to answer `1+1` without tools.
The probes made no repository changes.

## Codex CLI

The probe used `codex exec --json --ephemeral` with the read-only sandbox.
The parent requested the native spawn tool with `gpt-5.6-luna` and `cylon-routing-invalid-model`.

The parent reported that the first spawn returned a task name and the child answered `2`.
The CLI tool router also reported `Unknown model` for the invalid request on standard error.
The JSONL stream exposed the parent reports and turn events only.
The successful child's selected model remains unconfirmed.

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

## Verify the Cylon handoff

A separate Codex CLI smoke test used an isolated Cylon API and the installed work management skill.
The test configured a High route for `gpt-5.6-luna` with strict model enforcement off.
The orchestrator read the handoff and called the native delegation tool with its structured model argument.
The child started one Cylon execution before it answered `2`.
The orchestrator completed that execution and verified its history and the item’s Awaiting Review status.
History kept the request and stored `unknown` as the actual model.
This test made no repository changes.

API lifecycle tests exercise confirmed mismatch completion and both recovery decisions.
The live probes did not reproduce a transport timeout.
The dispatch procedure requires reconciliation and pauses when the harness and Cylon leave the outcome uncertain.

## Reproduce the probes

Run these commands from an empty temporary directory with the respective CLI already signed in.

```sh
codex exec --json --ephemeral --skip-git-repo-check --sandbox read-only \
  'Use the native subagent tool twice. First request gpt-5.6-luna, then request cylon-routing-invalid-model. Each child must only answer 1+1 with no tools. Check structured spawn results for actual model evidence and report it. Do not access files.' \
  </dev/null >codex.jsonl 2>codex.err

copilot --no-auto-update --disable-builtin-mcps --no-custom-instructions \
  --output-format json --available-tools=task --allow-tool=task --log-dir . \
  -p 'Use the native task tool twice. First request gpt-5.6-sol, then request cylon-routing-invalid-model. Each child must only answer 1+1 with no tools. Check structured spawn results for actual model evidence and report it. Do not access files.' \
  </dev/null >copilot.jsonl 2>copilot.err
```

## Verification limits

These results cover only the tested non-interactive CLI surfaces.
Codex Work, Copilot in an IDE, and other client versions remain untested.
The Plan defers live probes for Claude Code.
