#!/usr/bin/env bash
set -euo pipefail
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
repo=$(cd "$(dirname "$0")/../.." && pwd)
export HOME="$root/home" XDG_DATA_HOME="$root/data" FIXTURE="$root/fixture"
architecture="${1:-x86_64}"
case "$architecture" in
    x86_64) archive=cylon-linux-x64.tar.gz; collector=linux-amd64 ;;
    aarch64) archive=cylon-linux-arm64.tar.gz; collector=linux-arm64 ;;
    *) exit 2 ;;
esac
mkdir -p "$HOME" "$FIXTURE/app/api" "$FIXTURE/app/telemetry" "$FIXTURE/app/collector/$collector" "$root/bin"
printf '1.2.3\n' > "$FIXTURE/app/version.txt"
for file in cylon api/Cylon.Api telemetry/Cylon.Telemetry collector/$collector/otelcol; do
    printf '#!/bin/sh\nexit 0\n' > "$FIXTURE/app/$file"
    chmod +x "$FIXTURE/app/$file"
done
tar -czf "$FIXTURE/$archive" -C "$FIXTURE/app" .
(cd "$FIXTURE" && sha256sum "$archive" > "$archive.sha256")
export FIXTURE_ARCHITECTURE="$architecture"
cat > "$root/bin/uname" <<'SHIM'
#!/usr/bin/env bash
case "$1" in
    -s) echo Linux ;;
    -m) echo "$FIXTURE_ARCHITECTURE" ;;
    *) exit 2 ;;
esac
SHIM
chmod +x "$root/bin/uname"
cat > "$root/bin/getconf" <<'SHIM'
#!/usr/bin/env bash
case "$1" in
    GNU_LIBC_VERSION) echo 'glibc fixture' ;;
    LONG_BIT) echo "${FIXTURE_LONG_BIT:-64}" ;;
    *) exit 2 ;;
esac
SHIM
chmod +x "$root/bin/getconf"
cat > "$root/bin/curl" <<'SHIM'
#!/usr/bin/env bash
set -euo pipefail
url=${@: -1}
if [[ "$url" == */releases/latest ]]; then
    printf 'https://github.com/Xin-Software/Cylon/releases/tag/%s' "$(cat "$FIXTURE/latest")"
elif [[ "$url" == */releases/download/v1.2.3/* ]]; then
    cp "$FIXTURE/${url##*/}" "$2"
else
    exit 22
fi
SHIM
chmod +x "$root/bin/curl"
printf '#!/bin/sh\nexit 99\n' > "$root/bin/gh"
chmod +x "$root/bin/gh"
export PATH="$root/bin:$PATH"
printf 'v1.2.3\n' > "$FIXTURE/latest"
bash "$repo/scripts/install.sh"
[[ $(<"$XDG_DATA_HOME/cylon/current/version.txt") == 1.2.3 ]]
bash "$repo/scripts/install.sh" --version 1.2.3
[[ $(<"$XDG_DATA_HOME/cylon/current/version.txt") == 1.2.3 ]]
active=$(readlink "$XDG_DATA_HOME/cylon/current")
printf 'bad-tag\n' > "$FIXTURE/latest"
if bash "$repo/scripts/install.sh"; then exit 1; fi
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]
printf 'v1.2.3\n' > "$FIXTURE/latest"
mv "$FIXTURE/$archive.sha256" "$FIXTURE/checksum"
if bash "$repo/scripts/install.sh"; then exit 1; fi
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]
printf '%064d *%s\n' 0 "$archive" > "$FIXTURE/$archive.sha256"
if bash "$repo/scripts/install.sh"; then exit 1; fi
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]
mv "$FIXTURE/checksum" "$FIXTURE/$archive.sha256"
cp "$FIXTURE/$archive" "$FIXTURE/good-archive"
cp "$FIXTURE/$archive.sha256" "$FIXTURE/good-checksum"
printf '9.9.9\n' > "$FIXTURE/app/version.txt"
tar -czf "$FIXTURE/$archive" -C "$FIXTURE/app" .
(cd "$FIXTURE" && sha256sum "$archive" > "$archive.sha256")
if bash "$repo/scripts/install.sh"; then exit 1; fi
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]
mv "$FIXTURE/good-archive" "$FIXTURE/$archive"
mv "$FIXTURE/good-checksum" "$FIXTURE/$archive.sha256"
bash "$repo/scripts/install.sh" --archive "$FIXTURE/$archive"
[[ $(<"$XDG_DATA_HOME/cylon/current/version.txt") == 1.2.3 ]]
active=$(readlink "$XDG_DATA_HOME/cylon/current")

if output=$(FIXTURE_LONG_BIT=32 bash "$repo/scripts/install.sh" --archive "$FIXTURE/$archive" 2>&1); then
    echo 'Unexpected success on a 32-bit userspace.' >&2
    exit 1
fi
[[ "$output" == *"requires a 64-bit userspace"* ]]
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]

mv "$FIXTURE/app/collector/$collector/otelcol" "$FIXTURE/wrong-collector"
tar -czf "$FIXTURE/$archive" -C "$FIXTURE/app" .
(cd "$FIXTURE" && sha256sum "$archive" > "$archive.sha256")
if output=$(bash "$repo/scripts/install.sh" --archive "$FIXTURE/$archive" 2>&1); then exit 1; fi
[[ "$output" == *"Missing executable: collector/$collector/otelcol"* ]]
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]

if output=$(FIXTURE_ARCHITECTURE=armv7l bash "$repo/scripts/install.sh" 2>&1); then exit 1; fi
[[ "$output" == *"Unsupported Linux architecture: armv7l"* ]]
[[ $(readlink "$XDG_DATA_HOME/cylon/current") == "$active" ]]
