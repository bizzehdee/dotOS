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

# dk_fix_cortex_a53 <arch> <image>: keeps two faults of the Cortex-A53 out of a linked arm64 image (#244). build.sh has built the tool.
dk_fix_cortex_a53() {
    [ "$1" = arm64 ] || return 0
    dotnet "$dk_repo_root/tools/CortexA53/bin/Release/net11.0/dk-a53.dll" "$2" || dk_die "working around the Cortex-A53's errata in $2 failed"
}

# dk_link_kernel <arch> <output.elf> <object>...: links with src/Kernel/Linker/<arch>.ld.
# Any undefined symbol, or any input section the script does not place, fails the link. Position independent, so Limine can put
# it anywhere (#105). It writes the relocations before it maps the image, so those in read-only sections do no harm.
dk_link_kernel() {
    local arch="$1" output="$2"
    shift 2
    ld.lld -nostdlib -pie --no-dynamic-linker -z notext -z rodynamic -z max-page-size=4096 -z noexecstack \
        --orphan-handling=error --fatal-warnings \
        -L "$dk_repo_root/src/Kernel/Linker" -T "$arch.ld" \
        -o "$output" "$@" \
        || dk_die "linking $output failed"
    dk_fix_cortex_a53 "$arch" "$output"
}

# dk_assemble_user <arch> <object dir>: assembles the user runtime's src/User/Runtime/<Arch>/*.S and Common/*.S (the
# subsystem note, #49), and the kernel's Hal/<Arch>/RuntimeStubs.S (the runtime helpers ILC calls, which hold nothing
# privileged), printing each object.
dk_assemble_user() {
    local arch="$1" object_dir="$2"
    local target source object
    local -a arch_flags sources
    target=$(dk_clang_target "$arch")
    mapfile -t arch_flags < <(dk_clang_arch_flags "$arch")
    mkdir -p "$object_dir"
    sources=("$dk_repo_root/src/User/Runtime/$(dk_hal_dir "$arch")"/*.S "$dk_repo_root/src/User/Runtime/Common"/*.S
        "$dk_repo_root/src/Kernel/Hal/$(dk_hal_dir "$arch")/RuntimeStubs.S")
    [ "$arch" != arm64 ] || sources+=("$dk_repo_root/src/Kernel/Hal/Arm64/CortexA53Veneers.S")
    for source in "${sources[@]}"; do
        object="$object_dir/$(basename "${source%.S}").o"
        clang --target="$target" "${arch_flags[@]}" -c -g -nostdinc -Werror -o "$object" "$source" >&2 \
            || dk_die "assembling ${source#"$dk_repo_root/"} failed"
        printf '%s\n' "$object"
    done
}

# dk_link_user <arch> <output> <object>...: a user program as a static position-independent executable (#30):
# no interpreter, no text relocations, relocation read-only data and every symbol bound at link time, so the only
# relocations left are RELATIVE ones the kernel's loader applies. riscv64 links without relaxation, so no code
# relies on gp, which nothing sets. What a debugger wants stays in symbols/<program>, beside the directory of the
# output: it is most of a program's size, and everything in the initrd takes memory (#120). Names of functions stay. Both have the same build ID, by which
# a crash report names the program (#206).
dk_link_user() {
    local arch="$1" output="$2" full
    shift 2
    local -a extra=()
    [ "$arch" = riscv64 ] && extra+=(--no-relax)
    full="$(dirname "$(dirname "$output")")/symbols/$(basename "$output")"
    mkdir -p "$(dirname "$output")" "$(dirname "$full")"
    ld.lld -pie --build-id=fast --eh-frame-hdr --no-dynamic-linker -z text -z relro -z now -z noexecstack -z max-page-size=4096 \
        --fatal-warnings -e _start "${extra[@]}" -o "$full" "$@" \
        || dk_die "linking $output failed"
    dk_fix_cortex_a53 "$arch" "$full"
    llvm-objcopy --strip-debug "$full" "$output" || dk_die "stripping $output failed"
}
