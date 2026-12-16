# The architectures DotKernel builds for, and the per-architecture names each tool expects.

dk_supported_arches="x64 arm64"

# Prints the architectures selected by an --arch value ("all" or one architecture).
dk_arch_list() {
    case "$1" in
        all) printf '%s\n' $dk_supported_arches ;;
        x64|arm64) printf '%s\n' "$1" ;;
        *) dk_die "unsupported architecture '$1' (expected one of: $dk_supported_arches, all)" ;;
    esac
}

# ILC's --targetarch value.
dk_ilc_target_arch() {
    case "$1" in
        x64) printf 'x64' ;;
        arm64) printf 'arm64' ;;
    esac
}

# The instruction-set baseline from plan section 4: .NET 11's minimum for each architecture.
dk_ilc_instruction_set() {
    case "$1" in
        x64) printf 'x86-64-v2' ;;
        arm64) printf 'armv8-a' ;;
    esac
}

# The LLVM target triple clang assembles for.
dk_clang_target() {
    case "$1" in
        x64) printf 'x86_64-unknown-elf' ;;
        arm64) printf 'aarch64-unknown-elf' ;;
    esac
}

# The HAL directory under src/Kernel/Hal.
dk_hal_dir() {
    case "$1" in
        x64) printf 'X64' ;;
        arm64) printf 'Arm64' ;;
    esac
}

# Limine's name for the architecture: the value of ${ARCH} in limine.conf, used for the
# kernel's directory on the ESP.
dk_limine_arch() {
    case "$1" in
        x64) printf 'x86-64' ;;
        arm64) printf 'aarch64' ;;
    esac
}

# The UEFI loader's file name in /EFI/BOOT, as the firmware expects for the architecture.
dk_efi_loader() {
    case "$1" in
        x64) printf 'BOOTX64.EFI' ;;
        arm64) printf 'BOOTAA64.EFI' ;;
    esac
}
