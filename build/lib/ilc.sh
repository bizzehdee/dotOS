# Locating the pinned ILCompiler and compiling IL to an ELF object with it.

dk_ilc_project="$dk_repo_root/build/ilcompiler/IlCompiler.Restore.csproj"

# Restores the pinned ILCompiler for this host and prints the path of its ilc executable.
dk_ilc_path() {
    dotnet restore "$dk_ilc_project" --nologo --verbosity quiet >&2 \
        || dk_die "restoring the ILCompiler package failed"
    local tools_dir
    tools_dir=$(dotnet msbuild "$dk_ilc_project" -nologo -getProperty:IlcToolsDir)
    local candidate
    tools_dir=$(dk_full_path "$tools_dir")
    for candidate in "$tools_dir/ilc" "$tools_dir/ilc.exe"; do
        if [ -x "$candidate" ]; then
            printf '%s\n' "$candidate"
            return 0
        fi
    done
    dk_die "ilc not found in $tools_dir"
}

# dk_ilc_compile <ilc> <arch> <input.dll> <corlib.dll> <output.o> [<jit library>]
# The exact flags are recorded in a response file next to the object, and documented in wiki page Toolchain.
# A JIT library is given only where ILC's package lacks one for <arch> (build/lib/clrjit.sh).
# The kernel and the probe compile as a native library (--nativelib): their entry points are exports.
dk_ilc_compile() {
    dk_ilc_compile_kind library "$@"
}

# dk_ilc_compile_program <ilc> <arch> <program.dll> <corlib.dll> <output.o> <jit library or ""> <runtime.dll>: as
# dk_ilc_compile, for a user program (#42): without --nativelib, so ILC generates __managed__Main around the program's
# Main, which the user runtime calls. The runtime is its own assembly (#45), and every other assembly beside the program
# but the corlib (libraries of IPC interfaces, #46) is compiled into the image too.
dk_ilc_compile_program() {
    dk_ilc_compile_kind program "$@"
}

# With dk_debug_build=yes it does not optimise (#200), so that each local variable has a place for as long as it is in scope. That needs IL which the C# compiler did
# not optimise either.
dk_ilc_compile_kind() {
    local kind="$1" ilc="$2" arch="$3" input="$4" corlib="$5" output="$6" jit="${7:-}" second="${8:-}"
    local rsp="${output%.o}.ilc.rsp"
    mkdir -p "$(dirname "$output")"
    {
        printf '%s\n' "$input"
        if [ -n "$second" ]; then
            printf '%s\n' "$second"
            local other
            for other in "$(dirname "$input")"/*.dll; do
                case "$(basename "$other")" in
                    "$(basename "$input")"|"$(basename "$second")"|DotOS.Corlib.dll) ;;
                    *) printf '%s\n' "$other" ;;
                esac
            done
        fi
        printf -- '-r:%s\n' "$corlib"
        printf -- '--systemmodule:DotOS.Corlib\n'
        printf -- '--targetos:linux\n'
        printf -- '--targetarch:%s\n' "$(dk_ilc_target_arch "$arch")"
        printf -- '--instruction-set:%s,-optimistic\n' "$(dk_ilc_instruction_set "$arch")"
        [ "${dk_debug_build:-}" = yes ] || printf -- '-O\n'
        printf -- '-g\n'
        # Signed return addresses (PAC, #105): instructions that do nothing on a CPU without it.
        [ "$arch" != arm64 ] || printf -- '--codegenopt:JitPacEnabled=1\n'
        if [ "$kind" = library ]; then
            printf -- '--nativelib\n'
        fi
        printf -- '--stacktracedata:none\n'
        printf -- '--reflectiondata:none\n'
        printf -- '-o:%s\n' "$output"
        if [ -n "$jit" ]; then
            printf -- '--jitpath:%s\n' "$jit"
        fi
    } > "$rsp"
    "$ilc" "@$rsp" || dk_die "ilc failed for $input ($arch)"
}
