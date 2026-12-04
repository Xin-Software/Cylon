#!/usr/bin/env bash
set -euo pipefail

release_tag="$1"
git fetch --tags origin
python3 scripts/validate-release-version.py "${release_tag#v}" --retry >/dev/null
latest_flag="$(python3 scripts/validate-release-version.py "${release_tag#v}" --retry --latest-flag)"
if gh release view "$release_tag" >/dev/null 2>&1; then
    echo "Release $release_tag already exists. Inspect it before recovery." >&2
    exit 1
fi
if ! git show-ref --verify --quiet "refs/tags/$release_tag"; then
    git config user.name 'github-actions[bot]'
    git config user.email '41898282+github-actions[bot]@users.noreply.github.com'
    git tag -a "$release_tag" -m "Release $release_tag"
    git push origin "refs/tags/$release_tag"
fi
latest_args=()
if [[ -n "$latest_flag" ]]; then latest_args=("$latest_flag"); fi
gh release create "$release_tag" --verify-tag --generate-notes "${latest_args[@]}" \
    artifacts/cylon-linux-x64.tar.gz artifacts/cylon-linux-x64.tar.gz.sha256 \
    artifacts/cylon-linux-arm64.tar.gz artifacts/cylon-linux-arm64.tar.gz.sha256 \
    artifacts/cylon-win-x64.tar.gz artifacts/cylon-win-x64.tar.gz.sha256 \
    scripts/install.sh scripts/install.ps1
