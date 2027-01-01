#!/usr/bin/env bash
# Starts QEMU paused with its gdbstub on 127.0.0.1, logging interrupts and exceptions (-d int) to
# out/<arch>/qemu.log, then GDB with the kernel's symbols, connected. The serial console stays on
# this terminal. Quitting GDB stops QEMU.
#
# usage: debug.sh --arch x64|arm64|riscv64 [--test] [--gdb-port N]   (default port 1234)
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/messages.sh"

arch=""
gdb_port=1234
run_options=()
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch="$2"; shift 2 ;;
        --test) run_options+=(--test); shift ;;
        --gdb-port) [ $# -ge 2 ] || dk_die "--gdb-port needs a value"; gdb_port="$2"; shift 2 ;;
        -h|--help) printf 'usage: %s --arch x64|arm64|riscv64 [--test] [--gdb-port N]\n' "$(basename "$0")"; exit 0 ;;
        *) dk_die "unknown option '$1'" ;;
    esac
done
case "$arch" in
    x64) host_arch=x86_64 ;;
    arm64) host_arch=aarch64 ;;
    riscv64) host_arch=riscv64 ;;
    *) dk_die "--arch must be x64, arm64 or riscv64" ;;
esac

kernel="$dk_repo_root/out/$arch/kernel.elf"
[ -f "$kernel" ] || dk_die "$kernel is missing; run build/build.sh --arch $arch first"

# gdb-multiarch debugs any architecture; a plain gdb only its own host's.
if command -v gdb-multiarch >/dev/null 2>&1; then
    gdb=gdb-multiarch
elif command -v gdb >/dev/null 2>&1 && [ "$(uname -m)" = "$host_arch" ]; then
    gdb=gdb
else
    dk_die "no GDB for $arch: install gdb-multiarch"
fi

# stdin from /dev/null keeps QEMU's serial from taking over the terminal GDB needs.
"$dk_repo_root/build/run.sh" --arch "$arch" "${run_options[@]}" --gdb-port "$gdb_port" \
    -- -d int -D "$dk_repo_root/out/$arch/qemu.log" < /dev/null &
run_pid=$!
trap 'kill "$run_pid" 2>/dev/null || true' EXIT

# The script shows strings, arrays and collections as C# has them.
"$gdb" -q "$kernel" -ex "source $dk_repo_root/tools/gdb/dotos.py" -ex "target remote 127.0.0.1:$gdb_port"
