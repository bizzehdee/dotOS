#!/usr/bin/env bash
# Starts QEMU paused with its gdbstub on 127.0.0.1, logging interrupts and exceptions (-d int) to
# out/<arch>/qemu.log, then GDB with the kernel's symbols, connected. The serial console stays on
# this terminal. Quitting GDB stops QEMU.
#
# What follows -- is for GDB, which an editor then talks to over this script's standard input and output (#192):
# `-i dap` for GDB's own debug adapter. Microsoft's C/C++ extension passes --interpreter=mi, which does the same. The editor connects GDB to
# 127.0.0.1:<port> itself, and the serial console goes to out/<arch>/serial.log. QEMU ends with GDB, and GDB with QEMU.
#
# usage: debug.sh --arch x64|arm64|riscv64 [--program NAME[=FILE]]... [--test | --scenario NAME] [--gdb-port N] [--attach] [-- GDB arguments]   (default port 1234)
#   --program NAME[=FILE]  also debug the driver, service or app NAME, each time that it starts (tools/gdb/programs.py); FILE is the program with its
#             debug information, out/<arch>/symbols/NAME unless given
#   --attach  start no QEMU: one that `run.sh --gdb-port N` started is there already, and goes on afterwards
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/messages.sh"

usage="usage: $(basename "$0") --arch x64|arm64|riscv64 [--program NAME[=FILE]]... [--test | --scenario NAME] [--gdb-port N] [--attach] [-- GDB arguments]"
arch=""
gdb_port=1234
run_options=()
for_editor=0
attach=0
gdb_options=()
programs=()
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch="$2"; shift 2 ;;
        --test) run_options+=(--test); shift ;;
        --scenario) [ $# -ge 2 ] || dk_die "--scenario needs a value"; run_options+=(--scenario "$2"); shift 2 ;;
        --program) [ $# -ge 2 ] || dk_die "--program needs a value"; programs+=("$2"); shift 2 ;;
        --gdb-port) [ $# -ge 2 ] || dk_die "--gdb-port needs a value"; gdb_port="$2"; shift 2 ;;
        --attach) attach=1; shift ;;
        -h|--help) printf '%s\n' "$usage"; exit 0 ;;
        # The C/C++ extension puts this before what its settings say.
        --interpreter=*) for_editor=1; gdb_options+=("$1"); shift ;;
        --) for_editor=1; shift; break ;;
        *) dk_die "unknown option '$1'" ;;
    esac
done
set -- "${gdb_options[@]}" "$@"
case "$gdb_port" in ''|*[!0-9]*) dk_die "--gdb-port must be a number" ;; esac
case "$arch" in
    x64) host_arch=x86_64 ;;
    arm64) host_arch=aarch64 ;;
    riscv64) host_arch=riscv64 ;;
    *) dk_die "--arch must be x64, arm64 or riscv64" ;;
esac

out_dir="$dk_repo_root/out/$arch"
kernel="$out_dir/kernel.elf"
[ -f "$kernel" ] || dk_die "$kernel is missing; run build/build.sh --arch $arch first"

# gdb-multiarch debugs any architecture; a plain gdb only its own host's.
if command -v gdb-multiarch >/dev/null 2>&1; then
    gdb=gdb-multiarch
elif command -v gdb >/dev/null 2>&1 && [ "$(uname -m)" = "$host_arch" ]; then
    gdb=gdb
else
    dk_die "no GDB for $arch: install gdb-multiarch"
fi

# The script shows strings, arrays and collections as C# has them.
# Not Linux, which GDB takes it for: there it steps a riscv64 CPU with a breakpoint of its own and without all others, and whatever an interrupt starts
# meanwhile runs past them.
scripts=(-iex "set osabi none" -iex "source $dk_repo_root/tools/gdb/dotos.py")
[ ${#programs[@]} = 0 ] || scripts+=(-iex "source $dk_repo_root/tools/gdb/programs.py")
for program in "${programs[@]}"; do
    name=${program%%=*}
    file=$out_dir/symbols/$name
    case "$program" in *=*) file=${program#*=} ;; esac
    [[ $name =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]] || dk_die "'$name' cannot be the name of a program"
    case "$file" in *[\"\\]*) dk_die "GDB takes no quotation mark or backslash in the path of '$file'" ;; esac
    [ -f "$file" ] || dk_die "$file is missing: there is no program $name, or it is not built"
    scripts+=(-iex "dotos-program $name \"$(realpath "$file")\"")
done
run=("$dk_repo_root/build/run.sh" --arch "$arch" "${run_options[@]}" --gdb-port "$gdb_port" -- -d int -D "$out_dir/qemu.log")

if [ "$attach" = 1 ]; then
    [ "$for_editor" = 1 ] || set -- -ex "target remote 127.0.0.1:$gdb_port"
    exec "$gdb" -q "${scripts[@]}" "$kernel" "$@"
fi

if [ "$for_editor" = 0 ]; then
    # stdin from /dev/null keeps QEMU's serial from taking over the terminal GDB needs.
    "${run[@]}" < /dev/null &
    run_pid=$!
    trap 'kill "$run_pid" 2>/dev/null || true' EXIT
    "$gdb" -q "${scripts[@]}" "$kernel" -ex "target remote 127.0.0.1:$gdb_port"
    exit
fi

# GDB would connect to whatever is there. Binding, unlike connecting, disturbs nobody.
"$gdb" -q -nx -batch -ex "python import socket; s = socket.socket(); s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1); s.bind(('127.0.0.1', $gdb_port))" \
    </dev/null >/dev/null 2>&1 || dk_die "port $gdb_port on 127.0.0.1 is in use, or this GDB has no Python; see --gdb-port"

# Standard output is the editor's.
"${run[@]}" < /dev/null > "$out_dir/serial.log" 2>&1 &
run_pid=$!
# GDB waits for QEMU to listen. <&0, as a background job would otherwise get /dev/null.
"$gdb" -q -iex "set tcp connect-timeout 60" "${scripts[@]}" "$@" <&0 &
gdb_pid=$!
trap 'kill "$gdb_pid" "$run_pid" 2>/dev/null || true' EXIT
trap 'exit 143' TERM HUP
# How the C/C++ extension stops the kernel. A trapped signal ends `wait` early.
interrupted=0
trap 'interrupted=1; kill -INT "$gdb_pid" 2>/dev/null || true' INT
while :; do
    status=0
    wait -n "$gdb_pid" "$run_pid" || status=$?
    [ "$interrupted" = 1 ] || break
    interrupted=0
done
if kill -0 "$gdb_pid" 2>/dev/null; then
    printf 'QEMU ended with status %s; see %s\n' "$status" "$out_dir/serial.log" >&2
    # GDB tells the editor, if it was connected. One that still waits for QEMU would do so for a minute.
    for _ in $(seq 20); do
        kill -0 "$gdb_pid" 2>/dev/null || break
        sleep 0.1
    done
fi
exit "$status"
