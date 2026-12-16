#!/usr/bin/env bash
# Builds DotKernel for one or every architecture. Output goes to out/ at the repository root.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/messages.sh"
. "$dk_repo_root/build/lib/arch.sh"
. "$dk_repo_root/build/lib/ilc.sh"

usage() {
    printf 'usage: %s --arch x64|arm64|all\n' "$(basename "$0")"
}

arch_option=""
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch_option="$2"; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; dk_die "unknown option '$1'" ;;
    esac
done
[ -n "$arch_option" ] || { usage >&2; exit 2; }

configuration=Release
out_dir="$dk_repo_root/out"
corlib_dll="$dk_repo_root/src/Corlib/bin/$configuration/net11.0/DotKernel.Corlib.dll"
probe_dll="$dk_repo_root/tests/RuntimeHelperProbe/bin/$configuration/net11.0/RuntimeHelperProbe.dll"

ilc=$(dk_ilc_path)
dk_info "ILCompiler: $ilc"

dk_info "compiling the runtime helper probe to IL"
dotnet build "$dk_repo_root/tests/RuntimeHelperProbe/RuntimeHelperProbe.csproj" --nologo --verbosity quiet \
    -c "$configuration" \
    || dk_die "C# build failed for the runtime helper probe"

for arch in $(dk_arch_list "$arch_option"); do
    dk_info "[$arch] compiling C# to IL"
    dotnet build "$dk_repo_root/src/Kernel/DotKernel.Kernel.csproj" --nologo --verbosity quiet \
        -c "$configuration" -p:KernelArch="$arch" \
        || dk_die "C# build failed for $arch"

    dk_info "[$arch] compiling IL to an ELF object"
    kernel_dll="$dk_repo_root/src/Kernel/bin/$arch/$configuration/net11.0/DotKernel.Kernel.dll"
    dk_ilc_compile "$ilc" "$arch" "$kernel_dll" "$corlib_dll" "$out_dir/$arch/obj/kernel.o"

    # The probe records which runtime helpers ILC demands (docs/toolchain.md, "Runtime helpers").
    # It is compiled with the kernel's flags and never linked.
    dk_info "[$arch] compiling the runtime helper probe"
    dk_ilc_compile "$ilc" "$arch" "$probe_dll" "$corlib_dll" "$out_dir/$arch/probe/probe.o"
done

dk_info "done"
