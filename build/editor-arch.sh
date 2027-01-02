#!/usr/bin/env bash
# Sets which architecture an editor shows the kernel as: the files of the other two then have no completion and no errors.
# Builds are not affected. Without it the editor shows x64.
#
# usage: editor-arch.sh --arch x64|arm64|riscv64
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"

usage() {
    printf 'usage: %s --arch x64|arm64|riscv64\n' "$(basename "$0")"
}

arch=""
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch="$2"; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; dk_die "unknown option '$1'" ;;
    esac
done
case "$arch" in
    x64|arm64|riscv64) ;;
    *) usage >&2; exit 2 ;;
esac

mkdir -p "$dk_repo_root/out"
cat > "$dk_repo_root/out/editor-arch.props" <<EOF
<Project>
  <PropertyGroup>
    <KernelArch Condition="'\$(KernelArch)' == ''">$arch</KernelArch>
  </PropertyGroup>
</Project>
EOF
dk_info "the editor shows the kernel as $arch; if it was open, run 'Developer: Reload Window' in it"
