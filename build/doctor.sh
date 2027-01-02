#!/usr/bin/env bash
# Says whether this computer has what building, running and debugging dotOS needs (#209), and how to get what is missing. Changes nothing.
#
# usage: doctor.sh       ends with 0 when nothing is missing
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"
. "$dk_repo_root/build/lib/arch.sh"

[ $# = 0 ] || { printf 'usage: %s\n' "$(basename "$0")" >&2; exit 2; }

# Where this computer's packages come from: the manager's command, and its column below.
install="" column=0
msys=mingw-w64-ucrt-x86_64
[ "${MSYSTEM:-}" != CLANGARM64 ] || msys=mingw-w64-clang-aarch64
case "$dk_host" in
    macos) install="brew install" column=3 ;;
    windows) install="pacman -S" column=4 ;;
    linux)
        if command -v apt-get >/dev/null 2>&1; then install="sudo apt install" column=1
        elif command -v dnf >/dev/null 2>&1; then install="sudo dnf install" column=2; fi ;;
esac

missing=()
# dk_row <found: yes or no> <what> <what for> <apt> <dnf> <brew> <pacman>
dk_row() {
    local found="$1" what="$2" purpose="$3" packages=""
    shift 3
    if [ "$found" = yes ]; then
        printf '  ok       %-22s %s\n' "$what" "$purpose"
        return
    fi
    [ "$column" = 0 ] || packages="${!column}"
    printf '  missing  %-22s %s%s\n' "$what" "$purpose" "${packages:+ (package: $packages)}"
    missing+=("${packages:-$what}")
}

# dk_tool <command> <what for> <apt> <dnf> <brew> <pacman>
dk_tool() {
    local found=no
    if type -P "$1" >/dev/null; then found=yes; fi
    dk_row "$found" "$@"
}

printf 'dotOS on %s, with bash %s\n\nBuilding\n' "$dk_host" "${BASH_VERSION%%(*}"
# From the directory with global.json, which says which SDK it has to be.
sdk=$(cd "$dk_repo_root" && dotnet --version 2>/dev/null) || sdk=""
wanted=$(sed -n 's/.*"version": "\([^"]*\)".*/\1/p' "$dk_repo_root/global.json")
if [ -n "$sdk" ]; then
    dk_row yes ".NET SDK $sdk" "compiling C#"
else
    printf '  missing  %-22s %s\n' ".NET SDK $wanted" "compiling C# (from https://dotnet.microsoft.com/download)"
    missing+=("")
fi
dk_tool clang "assembling" clang clang llvm "$msys-clang"
dk_tool ld.lld "linking" lld lld lld "$msys-lld"
dk_tool llvm-objcopy "separating debug information" llvm llvm llvm "$msys-llvm-tools"
dk_tool sgdisk "partitioning images" gdisk gdisk gptfdisk gptfdisk
dk_tool mformat "formatting images" mtools mtools mtools mtools
dk_tool curl "downloads" curl curl curl curl
dk_tool bzip2 "unpacking" bzip2 bzip2 bzip2 bzip2
dk_tool xz "unpacking" xz-utils xz xz xz
if [ "$dk_host" = linux ]; then
    for tool in git cmake make python3; do
        dk_tool "$tool" "the riscv64 compiler, built once" "$tool" "$tool" "" ""
    done
fi

printf '\nRunning\n'
# dk_machine <QEMU's architecture> <ours> <apt: QEMU> <dnf: QEMU> <apt: firmware> <dnf: firmware>
dk_machine() {
    local qemu="qemu-system-$1" found=no
    dk_tool "$qemu" "$2 machines" "$3" "$4" qemu "$msys-qemu"
    type -P "$qemu" >/dev/null && [ -n "$sdk" ] || return 0
    if dotnet run --file "$dk_repo_root/build/tools/FindFirmware.cs" -- "$qemu" "$2" >/dev/null 2>&1; then found=yes; fi
    dk_row "$found" "UEFI for $2" "starting them" "$5" "$6" qemu "$msys-qemu"
}
dk_machine x86_64 x64 qemu-system-x86 qemu-system-x86 ovmf edk2-ovmf
dk_machine aarch64 arm64 qemu-system-arm qemu-system-aarch64 qemu-efi-aarch64 edk2-aarch64
dk_machine riscv64 riscv64 qemu-system-riscv qemu-system-riscv qemu-efi-riscv64 edk2-riscv64

printf '\nDebugging\n'
found=no
if [ -n "$(dk_gdb riscv64)" ]; then found=yes; fi
dk_row "$found" "gdb" "every architecture" gdb-multiarch gdb gdb "$msys-gdb-multiarch"
dk_tool llvm-symbolizer "dk symbolize" llvm llvm llvm "$msys-llvm-tools"

[ "$dk_host" = linux ] || printf '\nriscv64 is built on Linux or WSL only. Images of it that were built there run here.\n'
if [ ${#missing[@]} != 0 ]; then
    packages=$(printf '%s\n' "${missing[@]}" | sed '/^$/d' | sort -u | tr '\n' ' ')
    [ -z "$packages" ] || printf '\nTo install what is missing:\n  %s\n' "${install:-install} ${packages% }"
    exit 1
fi
printf '\nNothing is missing.\n'
