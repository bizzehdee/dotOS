#!/usr/bin/env bash
# Makes a package of the system that build.sh built last (#166), for `pkg install` to put beside the one that runs.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"
. "$dk_repo_root/build/lib/arch.sh"
. "$dk_repo_root/build/lib/image.sh"

if [ $# -lt 1 ] || [ $# -gt 2 ]; then
    printf 'usage: %s <version> [<output>]\n' "$(basename "$0")" >&2
    exit 2
fi

esp="$dk_repo_root/out/esp"
output="${2:-$dk_repo_root/out/dotos-$1.dkpkg}"
dk_sign="$dk_repo_root/tools/Sign/bin/Release/net11.0/dk-sign.dll"
[ -d "$esp/$dk_image_system" ] && [ -f "$dk_sign" ] || dk_die "there is no system to package; run build/build.sh first"
dk_build_system_package "$esp" "$1" "" "$output"
dk_info "$output"
