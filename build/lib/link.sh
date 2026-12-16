# Assembling the kernel's assembly sources with clang and linking kernel.elf with ld.lld.

# dk_assemble <arch> <object dir>: assembles Hal/Common/*.S and Hal/<Arch>/*.S, printing each object.
dk_assemble() {
    local arch="$1" object_dir="$2"
    local target hal_root source relative object
    local -a arch_flags
    target=$(dk_clang_target "$arch")
    mapfile -t arch_flags < <(dk_clang_arch_flags "$arch")
    hal_root="$dk_repo_root/src/Kernel/Hal"
    mkdir -p "$object_dir"
    for source in "$hal_root"/Common/*.S "$hal_root/$(dk_hal_dir "$arch")"/*.S; do
        [ -e "$source" ] || continue
        relative="${source#"$hal_root/"}"
        object="$object_dir/$(printf '%s' "${relative%.S}" | tr '/' '_').o"
        clang --target="$target" "${arch_flags[@]}" -c -g -nostdinc -Werror -o "$object" "$source" >&2 \
            || dk_die "assembling $relative failed"
        printf '%s\n' "$object"
    done
}

# dk_link_kernel <arch> <output.elf> <object>...: links with src/Kernel/Linker/<arch>.ld.
# Any undefined symbol, or any input section the script does not place, fails the link.
dk_link_kernel() {
    local arch="$1" output="$2"
    shift 2
    ld.lld -nostdlib -static -z max-page-size=4096 -z noexecstack \
        --orphan-handling=error --fatal-warnings \
        -L "$dk_repo_root/src/Kernel/Linker" -T "$arch.ld" \
        -o "$output" "$@" \
        || dk_die "linking $output failed"
}
