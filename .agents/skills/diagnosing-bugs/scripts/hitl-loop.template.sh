#!/usr/bin/env bash
# Human-in-the-loop reproduction loop.
# Copy this file, edit the steps below, and run it.
# The agent runs the script; the user follows prompts in their terminal.
#
# Usage:
#   bash hitl-loop.template.sh
#
# Two helpers:
#   step "<instruction>"          → show instruction, wait for Enter
#   capture VAR "<question>"      → show question, read response into VAR
#
# At the end, captured values are printed as KEY=VALUE for the agent to parse.
#
# `capture` prints its value back to the terminal, where the agent reads it,
# so capture observations, and leave signing in to the user as a `step`.
# Replace the example steps and verdict below with the actual symptom.
# Return 1 when the symptom occurs, 0 when it does not, and 2 for invalid or aborted input.
# Never capture credentials or unredacted sensitive data.

set -euo pipefail

step() {
  printf '\n>>> %s\n' "$1"
  if ! read -r -p "    [Enter when done] " _; then
    printf 'Input ended before the observation was complete.\n' >&2
    exit 2
  fi
}

capture() {
  local var="$1" question="$2" answer
  printf '\n>>> %s\n' "$question"
  if ! read -r -p "    > " answer; then
    printf 'Input ended before the observation was complete.\n' >&2
    exit 2
  fi
  printf -v "$var" '%s' "$answer"
}

# --- edit below ---------------------------------------------------------

step "Open the app at http://localhost:3000 and sign in."

capture ERRORED "Click the 'Export' button. Did it throw an error? (y/n)"

capture ERROR_MSG "Paste the error message (or 'none'):"

# --- edit above ---------------------------------------------------------

printf '\n--- Captured ---\n'
printf 'ERRORED=%s\n' "$ERRORED"
printf 'ERROR_MSG=%s\n' "$ERROR_MSG"

case "$ERRORED" in
  y|Y|yes|YES) exit 1 ;;
  n|N|no|NO) exit 0 ;;
  *) printf 'Invalid response; enter y or n.\n' >&2; exit 2 ;;
esac
