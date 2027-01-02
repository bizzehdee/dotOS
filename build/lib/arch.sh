# The architectures dotOS builds for, and the per-architecture names each tool expects.

# The active architectures, which "all" selects (plan section 6, "Architecture policy").
dk_supported_arches="x64 arm64 riscv64"

# Prints the architectures selected by an --arch value ("all" or one architecture).
dk_arch_list() {
    case "$1" in
        all)
            # The JIT for riscv64 is built from source, on Linux only (build/lib/clrjit.sh).
            [ "$dk_host" = linux ] || { dk_info "leaving out riscv64, which is built on Linux or WSL only" >&2; set -- ${dk_supported_arches/riscv64/}; }
            [ "$dk_host" != linux ] || set -- $dk_supported_arches
            printf '%s\n' "$@" ;;
        x64|arm64|riscv64) printf '%s\n' "$1" ;;
        *) dk_die "unsupported architecture '$1' (expected one of: x64, arm64, riscv64, all)" ;;
    esac
}

# Succeeds when the kernel builds for the architecture. An architecture ILC targets can be added here
# before its HAL exists; until then only the runtime helper probe builds for it.
dk_arch_has_kernel() {
    case "$1" in
        x64|arm64|riscv64) return 0 ;;
        *) return 1 ;;
    esac
}

# ILC's --targetarch value.
dk_ilc_target_arch() {
    case "$1" in
        x64) printf 'x64' ;;
        arm64) printf 'arm64' ;;
        riscv64) printf 'riscv64' ;;
    esac
}

# The instruction-set baseline from plan section 4: .NET 11's minimum for each architecture.
dk_ilc_instruction_set() {
    case "$1" in
        x64) printf 'x86-64-v2' ;;
        arm64) printf 'armv8-a' ;;
        riscv64) printf 'base' ;;
    esac
}

# The LLVM target triple clang assembles for.
dk_clang_target() {
    case "$1" in
        x64) printf 'x86_64-unknown-elf' ;;
        arm64) printf 'aarch64-unknown-elf' ;;
        riscv64) printf 'riscv64-unknown-elf' ;;
    esac
}

# Extra flags clang assembles with. riscv64 objects must match ILC's: RV64GC with the double-float
# ABI (e_flags 0x5), or ld.lld refuses to link objects with different float ABIs.
dk_clang_arch_flags() {
    case "$1" in
        riscv64) printf '%s\n' -march=rv64gc -mabi=lp64d ;;
    esac
}

# The HAL directory under src/Kernel/Hal.
dk_hal_dir() {
    case "$1" in
        x64) printf 'X64' ;;
        arm64) printf 'Arm64' ;;
        riscv64) printf 'RiscV64' ;;
    esac
}

# Limine's name for the architecture: the value of ${ARCH} in limine.conf, used for the
# kernel's directory on the ESP.
dk_limine_arch() {
    case "$1" in
        x64) printf 'x86-64' ;;
        arm64) printf 'aarch64' ;;
        riscv64) printf 'riscv64' ;;
    esac
}

# The UEFI loader's file name in /EFI/BOOT, as the firmware expects for the architecture.
dk_efi_loader() {
    case "$1" in
        x64) printf 'BOOTX64.EFI' ;;
        arm64) printf 'BOOTAA64.EFI' ;;
        riscv64) printf 'BOOTRISCV64.EFI' ;;
    esac
}

# Prints the GDB that debugs the architecture, or nothing: gdb-multiarch does any, a plain gdb those that it was built for.
dk_gdb() {
    local name
    if type -P gdb-multiarch >/dev/null; then
        printf 'gdb-multiarch'
        return 0
    fi
    case "$1" in x64) name=i386:x86-64 ;; arm64) name=aarch64 ;; riscv64) name=riscv:rv64 ;; esac
    if type -P gdb >/dev/null && gdb -nx -batch -ex "set architecture $name" >/dev/null 2>&1 </dev/null; then printf 'gdb'; fi
}
