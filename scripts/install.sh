#!/usr/bin/env bash
set -euo pipefail

repo=Xin-Software/Cylon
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

if [[ "$(uname -s)" != Linux ]] || ! getconf GNU_LIBC_VERSION >/dev/null 2>&1; then
    echo "This installer requires glibc Linux." >&2
    exit 1
fi
architecture="$(uname -m)"
case "$architecture" in
    x86_64) rid=linux-x64; collector=linux-amd64 ;;
    aarch64) rid=linux-arm64; collector=linux-arm64 ;;
    *) echo "Unsupported Linux architecture: $architecture. Use x86_64 or aarch64." >&2; exit 1 ;;
esac
if [[ "$(getconf LONG_BIT)" != 64 ]]; then
    echo "This installer requires a 64-bit userspace." >&2
    exit 1
fi
archive_name="cylon-$rid.tar.gz"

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

archive="$stage/$archive_name"
if [[ -n "$local_archive" ]]; then
    cp -- "$local_archive" "$archive"
    cp -- "$local_archive.sha256" "$archive.sha256"
else
    if [[ -z "$version" ]]; then
        latest_url="$(curl -fsSL -o /dev/null -w '%{url_effective}' "https://github.com/$repo/releases/latest")" || { echo "Could not find the latest Cylon release." >&2; exit 1; }
        version="${latest_url##*/}"
    fi
    [[ "$version" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid release tag: $version" >&2; exit 1; }
    for asset in "$archive_name" "$archive_name.sha256"; do
        curl -o "$stage/$asset" -fsSL "https://github.com/$repo/releases/download/$version/$asset" || { echo "Could not download Cylon $version: $asset." >&2; exit 1; }
    done
fi

checksum="$(< "$archive.sha256")"
checksum_pattern='^([0-9a-f]{64}) [ *](.+)$'
if [[ ! "$checksum" =~ $checksum_pattern || "${BASH_REMATCH[2]}" != "$archive_name" ]]; then
    echo "Invalid checksum file for $archive_name." >&2
    exit 1
fi
expected="${BASH_REMATCH[1]}"
actual="$(sha256sum --binary < "$archive")"
if [[ "${actual%% *}" != "$expected" ]]; then
    echo "Checksum verification failed for $archive_name." >&2
    exit 1
fi

mkdir "$stage/app"
tar -xzf "$archive" -C "$stage/app"
installed_version="$(< "$stage/app/version.txt")"
if [[ ! "$installed_version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] ||
    [[ -n "$version" && "$version" != "v$installed_version" ]]; then
    echo "The archive version does not match the selected release." >&2
    exit 1
fi
for executable in cylon api/Cylon.Api telemetry/Cylon.Telemetry "collector/$collector/otelcol"; do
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
