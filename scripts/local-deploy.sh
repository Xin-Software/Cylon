#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
output="$(mktemp -d)"
trap 'rm -rf "$output"' EXIT

scripts/package-release.sh linux-x64 "$output"
scripts/install.sh --archive "$output/cylon-linux-x64.tar.gz"
