# Locating the pinned ILCompiler and compiling IL to an ELF object with it.

dk_ilc_project="$dk_repo_root/build/ilcompiler/IlCompiler.Restore.csproj"

# Restores the pinned ILCompiler for this host and prints the path of its ilc executable.
dk_ilc_path() {
    dotnet restore "$dk_ilc_project" --nologo --verbosity quiet >&2 \
        || dk_die "restoring the ILCompiler package failed"
    local tools_dir
    tools_dir=$(dotnet msbuild "$dk_ilc_project" -nologo -getProperty:IlcToolsDir)
    local candidate
    tools_dir="${tools_dir%/}"
    for candidate in "$tools_dir/ilc" "$tools_dir/ilc.exe"; do
        if [ -x "$candidate" ]; then
            printf '%s\n' "$candidate"
            return 0
        fi
    done
    dk_die "ilc not found in $tools_dir"
}

# dk_ilc_compile <ilc> <arch> <input.dll> <corlib.dll> <output.o> [<jit library>]
# The exact flags are recorded in a response file next to the object, and documented in docs/toolchain.md.
# A JIT library is given only where ILC's package lacks one for <arch> (build/lib/clrjit.sh).
dk_ilc_compile() {
    local ilc="$1" arch="$2" input="$3" corlib="$4" output="$5" jit="${6:-}"
    local rsp="${output%.o}.ilc.rsp"
    mkdir -p "$(dirname "$output")"
    {
        printf '%s\n' "$input"
        printf -- '-r:%s\n' "$corlib"
        printf -- '--systemmodule:DotKernel.Corlib\n'
        printf -- '--targetos:linux\n'
        printf -- '--targetarch:%s\n' "$(dk_ilc_target_arch "$arch")"
        printf -- '--instruction-set:%s,-optimistic\n' "$(dk_ilc_instruction_set "$arch")"
        printf -- '-O\n'
        printf -- '-g\n'
        printf -- '--nativelib\n'
        printf -- '--stacktracedata:none\n'
        printf -- '--reflectiondata:none\n'
        printf -- '-o:%s\n' "$output"
        if [ -n "$jit" ]; then
            printf -- '--jitpath:%s\n' "$jit"
        fi
    } > "$rsp"
    "$ilc" "@$rsp" || dk_die "ilc failed for $input ($arch)"
}
