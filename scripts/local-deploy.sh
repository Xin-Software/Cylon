#!/usr/bin/env bash
# Packs the Cylon CLI tool and copies the package to ~/.nupkg.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
destination="${HOME}/.nupkg"
output="$(mktemp -d)"
trap 'rm -rf "$output"' EXIT

dotnet pack "$repo_root/src/Cylon.Cli/Cylon.Cli.csproj" -c Release -o "$output"

mkdir -p "$destination"
for package in "$output"/*.nupkg; do
    cp "$package" "$destination/"
    echo "Copied $(basename "$package") to $destination"
done
