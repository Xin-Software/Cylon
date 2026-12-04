#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 2 ]]; then
    echo "Usage: package-release.sh {linux-x64|linux-arm64|win-x64} OUTPUT_DIRECTORY" >&2
    exit 2
fi

rid="$1"
case "$rid" in
    linux-x64) collector="linux-amd64/otelcol" ;;
    linux-arm64) collector="linux-arm64/otelcol" ;;
    win-x64) collector="windows-amd64/otelcol.exe" ;;
    *) echo "Unsupported runtime identifier: $rid" >&2; exit 2 ;;
esac

mkdir -p "$2"
output_dir="$(cd "$2" && pwd)"
cd "$(dirname "${BASH_SOURCE[0]}")/.."
cli_project=src/Cylon.Cli/Cylon.Cli.csproj
version="$(dotnet msbuild "$cli_project" -nologo -getProperty:Version | tr -d '\r')"
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Invalid Cylon version: $version" >&2
    exit 1
fi
if [[ "${GITHUB_REF_TYPE:-}" == tag && "${GITHUB_REF_NAME:-}" != "v$version" ]]; then
    echo "Release tag must match Cylon version v$version." >&2
    exit 1
fi

stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
CYLON_COLLECTOR_ARCHIVES="${CYLON_COLLECTOR_ARCHIVES:-$stage/collector-archives}" scripts/prepare-collector.sh "$rid"
app="$stage/app"
publish=(-c Release -r "$rid" --self-contained true)
dotnet publish "$cli_project" "${publish[@]}" -p:CylonStandalone=true -o "$app"
dotnet publish src/Cylon.Api/Cylon.Api.csproj "${publish[@]}" -o "$app/api"
dotnet publish src/Cylon.Telemetry/Cylon.Telemetry.csproj "${publish[@]}" -o "$app/telemetry"

cp LICENSE "$app/LICENSE"
install -D -m 0755 "src/Cylon.Cli/collector/$collector" "$app/collector/$collector"
printf '%s\n' "$version" > "$app/version.txt"
cd "$stage"
archive="cylon-$rid.tar.gz"
tar -czf "$archive" -C "$app" .
sha256sum --binary "$archive" > "$archive.sha256"
mv "$archive" "$archive.sha256" "$output_dir/"
