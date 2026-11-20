#!/usr/bin/env bash
# Copy this template and replace the example stages for the approved procedure.
# Capture only public values. Never enter secrets into this script.
# Use the provider's approved interface directly for secret storage.

set -euo pipefail

TOTAL_STAGES=0
STAGE_INDEX=0
PUBLIC_INPUT=""

stage() {
  STAGE_INDEX=$((STAGE_INDEX + 1))
  printf '\nStage %s/%s: %s\n' "$STAGE_INDEX" "$TOTAL_STAGES" "$1"
}

confirm() {
  local answer
  printf '%s [y/N] ' "$1"
  IFS= read -r answer || return 1
  case "$answer" in
    y|Y|yes|YES) return 0 ;;
    *) return 1 ;;
  esac
}

read_public() {
  printf '%s (public value only): ' "$1"
  IFS= read -r PUBLIC_INPUT
}

# Save KEY VALUE pairs to a new file only. Values use a restricted dotenv form.
save_public_values() {
  local destination="$1" key value
  shift
  if (( $# == 0 || $# % 2 != 0 )); then
    printf 'Supply at least one key and value pair.\n' >&2
    return 1
  fi
  local -a entries=("$@")
  while (( $# )); do
    key="$1"; value="$2"; shift 2
    if [[ ! "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ || ! "$value" =~ ^[A-Za-z0-9._:/@+-]*$ ]]; then
      printf 'The public key or value is not valid for this file format.\n' >&2
      return 1
    fi
  done
  if ! confirm "Create the new public-value file $destination?"; then
    printf 'Skipped file creation.\n'
    return 0
  fi
  if ! python3 - "$destination" "${entries[@]}" <<'PY'
import os
import sys

try:
    fd = os.open(sys.argv[1], os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "w", encoding="ascii") as output:
        for index in range(2, len(sys.argv), 2):
            output.write(f"{sys.argv[index]}={sys.argv[index + 1]}\n")
except OSError:
    sys.exit(1)
PY
  then
    printf 'Could not create the file; existing files are not overwritten.\n' >&2
    return 1
  fi
  printf 'Created %s with public values.\n' "$destination"
}

run_wizard() {
  TOTAL_STAGES=1
  stage "Example manual action"
  printf 'Replace this example with the verified manual instructions.\n'
  printf 'Use an approved provider interface directly for any secrets.\n'
  if ! confirm "Have you completed this stage?"; then
    printf 'Stopped before completion.\n'
    return 1
  fi
  # Optional for an approved public value and a new destination:
  # read_public "Project name"
  # save_public_values "./public-values.env" PROJECT_NAME "$PUBLIC_INPUT"
  printf '\nCompleted %s/%s stages.\n' "$STAGE_INDEX" "$TOTAL_STAGES"
}

run_wizard "$@"
