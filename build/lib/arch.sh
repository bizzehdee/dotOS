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
