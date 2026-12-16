# Building the riscv64 cross-JIT that ILC loads, from pinned dotnet/runtime source (docs/toolchain.md,
# "riscv64 JIT"). ILCompiler's package ships JITs for x64 and arm64 targets but none for riscv64.

. "$dk_repo_root/build/clrjit.env"

# The directories of dotnet/runtime that the native JIT build reads.
dk_clrjit_sparse_dirs="eng src/coreclr src/native"

# CMake arguments for build-runtime.sh. The first builds the community-supported cross-JITs, riscv64
# among them. The other two leave out runtime parts the JIT does not use and whose headers a build
# host would otherwise need: the single-file host (Kerberos) and LTTng event tracing.
dk_clrjit_cmake_args="-DCLR_CMAKE_BUILD_COMMUNITY_ALTJITS=1 -DCLR_CROSS_COMPONENTS_BUILD=1 -DFEATURE_EVENTSOURCE_XPLAT=0"

# The host architecture in dotnet/runtime's spelling.
dk_clrjit_host_arch() {
    case "$(uname -m)" in
        x86_64|amd64) printf 'x64' ;;
        aarch64|arm64) printf 'arm64' ;;
        *) dk_die "building the riscv64 JIT needs an x64 or arm64 host, not $(uname -m)" ;;
    esac
}

# dk_clrjit_path <arch>: prints the JIT library ILC must load for <arch>, or nothing when ILC's own
# package has it. For riscv64 it builds the JIT into .cache/clrjit/<commit>/ the first time, and checks
# the cached file against the SHA-256 recorded then on every later build.
dk_clrjit_path() {
    [ "$1" = riscv64 ] || return 0

    [ "$(uname -s)" = Linux ] || dk_die "building the riscv64 JIT needs a Linux host (WSL on Windows); x64 and arm64 build on any host"
    local host_arch ilc_version
    host_arch=$(dk_clrjit_host_arch)
    ilc_version=$(dotnet msbuild "$dk_ilc_project" -nologo -getProperty:IlcVersion)
    [ "$DK_CLRJIT_TAG" = "v$ilc_version" ] \
        || dk_die "build/clrjit.env pins $DK_CLRJIT_TAG, but ILCompiler is $ilc_version; the JIT must come from the same tag (v$ilc_version)"

    local cache_dir="$dk_repo_root/.cache/clrjit/$DK_CLRJIT_COMMIT"
    local jit="$cache_dir/libclrjit_unix_riscv64_$host_arch.so"
    if [ -f "$jit" ] && [ -f "$jit.sha256" ]; then
        [ "$(dk_sha256 "$jit")" = "$(cat "$jit.sha256")" ] \
            || dk_die "$jit does not match the SHA-256 recorded when it was built. Refusing to use it. Delete $cache_dir to rebuild it."
        printf '%s\n' "$jit"
        return 0
    fi

    dk_clrjit_build "$cache_dir" "$host_arch" "$jit"
    printf '%s\n' "$jit"
}

# dk_clrjit_build <cache dir> <host arch> <jit path>: clones the pinned commit, builds the JITs and keeps
# only the riscv64 one. The source and build trees are deleted afterwards; the log stays.
dk_clrjit_build() {
    local cache_dir="$1" host_arch="$2" jit="$3"
    local source_dir="$cache_dir/source" log="$cache_dir/build.log"
    dk_require_tool git "git"
    dk_require_tool cmake "CMake"
    dk_require_tool make "make"
    dk_require_tool python3 "Python 3"
    dk_require_tool clang "LLVM"

    dk_info "building the riscv64 JIT from dotnet/runtime $DK_CLRJIT_TAG (once; log: $log)" >&2
    rm -rf "$source_dir"
    mkdir -p "$cache_dir"
    rm -f "$jit" "$jit.sha256"

    # Shallow, without blobs outside the sparse directories: about 200 MB instead of the whole tree.
    git -c advice.detachedHead=false clone --quiet --depth 1 --filter=blob:none --sparse \
        --branch "$DK_CLRJIT_TAG" "$DK_CLRJIT_REPOSITORY" "$source_dir" >&2 \
        || dk_die "cloning $DK_CLRJIT_REPOSITORY at $DK_CLRJIT_TAG failed"
    # shellcheck disable=SC2086 # the sparse directory list is split on purpose.
    git -C "$source_dir" sparse-checkout set $dk_clrjit_sparse_dirs >&2 \
        || dk_die "checking out $dk_clrjit_sparse_dirs from dotnet/runtime failed"
    local head
    head=$(git -C "$source_dir" rev-parse HEAD)
    [ "$head" = "$DK_CLRJIT_COMMIT" ] \
        || dk_die "$DK_CLRJIT_TAG of $DK_CLRJIT_REPOSITORY is commit $head, but build/clrjit.env pins $DK_CLRJIT_COMMIT. Refusing to build it."

    "$source_dir/src/coreclr/build-runtime.sh" "-$host_arch" -release -ninja false -component alljits \
        -cmakeargs "$dk_clrjit_cmake_args" > "$log" 2>&1 \
        || dk_die "building the JITs failed; see $log"

    local built="$source_dir/artifacts/bin/coreclr/linux.$host_arch.Release/$(basename "$jit")"
    [ -f "$built" ] || dk_die "the build did not produce $(basename "$jit"); see $log"
    cp "$built" "$jit"
    dk_sha256 "$jit" > "$jit.sha256"
    rm -rf "$source_dir"
}
