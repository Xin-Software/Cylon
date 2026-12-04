#!/usr/bin/env bash
set -euo pipefail
repo_root="$(cd "$(dirname "$0")/.." && pwd)"
artifact_dir="${CYLON_COLLECTOR_ARCHIVES:-$(mktemp -d)}"
mkdir -p "$artifact_dir"
prepare() {
  local platform="$1" archive="$2" digest="$3" executable="$4"
  local path="$artifact_dir/$archive"
  if [[ ! -f "$path" ]]; then
    curl --fail --location --output "$path" "https://github.com/open-telemetry/opentelemetry-collector-releases/releases/download/v0.166.0/$archive"
  fi
  printf '%s *%s\n' "$digest" "$path" | sha256sum --check --status || { echo "Collector archive checksum failed: $archive" >&2; exit 1; }
  mkdir -p "$repo_root/src/Cylon.Cli/collector/$platform"
  tar -xzf "$path" -C "$repo_root/src/Cylon.Cli/collector/$platform" "$executable"
}
prepare_linux_x64() {
  prepare linux-amd64 otelcol_0.166.0_linux_amd64.tar.gz b2feb1185c156dc9def40d800afe58977bc2c85b2560274147a4f631f3e0deda otelcol
}
prepare_linux_arm64() {
  prepare linux-arm64 otelcol_0.166.0_linux_arm64.tar.gz 5f7fd2c0481d04074ac9d94e5b565da1a5e7e4df15dd59a8172f5a8f95d2bec3 otelcol
}
prepare_windows() {
  prepare windows-amd64 otelcol_0.166.0_windows_amd64.tar.gz 20462a8d1dc069c5e2727c71ba0fe03370a63edb16f66c4de405696241f6c37c otelcol.exe
}
case "${1:-all}" in
  linux-x64) prepare_linux_x64 ;;
  linux-arm64) prepare_linux_arm64 ;;
  win-x64) prepare_windows ;;
  all) prepare_linux_x64; prepare_linux_arm64; prepare_windows ;;
  *) echo "Unknown Collector target: $1" >&2; exit 2 ;;
esac
