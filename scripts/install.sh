#!/usr/bin/env bash
set -euo pipefail

repo=Xin-Software/Cylon
archive_name=cylon-linux-x64.tar.gz
version=
local_archive=
if [[ $# == 2 && "$1" == --version ]]; then
    version="$2"
    [[ "$version" =~ ^v?[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid Cylon version: $version" >&2; exit 2; }
    version="v${version#v}"
elif [[ $# == 2 && "$1" == --archive ]]; then
    local_archive="$2"
    [[ -f "$local_archive" ]] || { echo "Archive not found: $local_archive" >&2; exit 2; }
elif [[ $# != 0 ]]; then
    echo "Usage: install.sh [--version VERSION | --archive FILE]" >&2
    exit 2
fi

if [[ "$(uname -s)" != Linux || "$(uname -m)" != x86_64 ]] || ! getconf GNU_LIBC_VERSION >/dev/null 2>&1; then
    echo "This installer requires glibc Linux x64." >&2
    exit 1
fi

data_home="${XDG_DATA_HOME:-$HOME/.local/share}"
if [[ "$data_home" != /* ]]; then
    data_home="$HOME/.local/share"
fi
install_root="$data_home/cylon"
bin_dir="$HOME/.local/bin"
entry="$bin_dir/cylon"
current="$install_root/current"
mkdir -p "$install_root/releases"
stage="$(mktemp -d "$install_root/.install-XXXXXXXX")"
trap 'rm -rf "$stage"' EXIT

if [[ -z "$local_archive" ]]; then
    if [[ -z "$version" ]]; then
        version="$(gh release view --repo "$repo" --json tagName --jq .tagName)"
    fi
    [[ "$version" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid release tag: $version" >&2; exit 1; }
    gh release download "$version" --repo "$repo" --pattern "$archive_name" --pattern "$archive_name.sha256" --dir "$stage"
    local_archive="$stage/$archive_name"
fi

read -r expected filename < "$local_archive.sha256"
if [[ ! "$expected" =~ ^[0-9a-f]{64}$ || "$filename" != "$archive_name" ]]; then
    echo "Invalid checksum file for $archive_name." >&2
    exit 1
fi
actual="$(sha256sum < "$local_archive")"
if [[ "${actual%% *}" != "$expected" ]]; then
    echo "Checksum verification failed for $archive_name." >&2
    exit 1
fi

mkdir "$stage/app"
tar -xzf "$local_archive" -C "$stage/app"
installed_version="$(< "$stage/app/version.txt")"
if [[ ! "$installed_version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] ||
    [[ -n "$version" && "$version" != "v$installed_version" ]]; then
    echo "The archive version does not match the selected release." >&2
    exit 1
fi
for executable in cylon api/Cylon.Api telemetry/Cylon.Telemetry collector/linux-amd64/otelcol; do
    [[ -x "$stage/app/$executable" ]] || { echo "Missing executable: $executable" >&2; exit 1; }
done

if [[ -e "$current" || -L "$current" ]]; then
    [[ -L "$current" ]] || { echo "Cannot replace $current." >&2; exit 1; }
fi
mkdir -p "$bin_dir"
if [[ -e "$entry" || -L "$entry" ]]; then
    if [[ ! -L "$entry" || "$(readlink "$entry")" != "$current/cylon" ]]; then
        echo "Another file owns $entry. Move it before installing Cylon." >&2
        exit 1
    fi
else
    ln -s "$current/cylon" "$entry"
fi

release="$install_root/releases/v$installed_version-${stage##*-}"
ln -s "$release" "$stage/current"
mv -T -- "$stage/app" "$release"
mv -Tf -- "$stage/current" "$current"
echo "Installed Cylon $installed_version at $entry."
case ":${PATH:-}:" in
    *":$bin_dir:"*) ;;
    *) echo "Add $bin_dir to PATH to run cylon." ;;
esac
