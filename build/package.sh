#!/usr/bin/env bash
# Makes the .dkpkg of one app or driver (#198): compiles its project, checks, signs and packs it, and builds nothing of the system but the libraries that
# go into every program. What did not change since the last time is not compiled again.
#
# The package is called what the program is: an app its AssemblyName in small letters, a driver what its manifest says. An app's version is its project's
# Version; a driver's is in its manifest. Files in the project's resources/ go with it.
#
# --configuration Debug is for the program's developer (#200): nothing in it is optimised, so that a debugger finds every local variable. Its package says what it is.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"
. "$dk_repo_root/build/lib/hash.sh"
. "$dk_repo_root/build/lib/arch.sh"
. "$dk_repo_root/build/lib/ilc.sh"
. "$dk_repo_root/build/lib/clrjit.sh"
. "$dk_repo_root/build/lib/link.sh"
configuration=Release
. "$dk_repo_root/build/lib/programs.sh"

usage="usage: $(basename "$0") [--arch x64|arm64|riscv64|all] [--version N.N.N] [--configuration Release|Debug] [--output FILE] PROJECT_DIR"
arch_option=all
version=""
output=""
program_configuration=Release
project=""
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch_option="$2"; shift 2 ;;
        --version) [ $# -ge 2 ] || dk_die "--version needs a value"; version="$2"; shift 2 ;;
        --configuration) [ $# -ge 2 ] || dk_die "--configuration needs a value"; program_configuration="$2"; shift 2 ;;
        --output) [ $# -ge 2 ] || dk_die "--output needs a value"; output="$2"; shift 2 ;;
        -h|--help) printf '%s\n' "$usage"; exit 0 ;;
        -*) dk_die "unknown option '$1'" ;;
        *) [ -z "$project" ] || dk_die "one project at a time"; project="$1"; shift ;;
    esac
done
[ -n "$project" ] || { printf '%s\n' "$usage" >&2; exit 2; }
[ -d "$project" ] || dk_die "there is no directory '$project'"
project=$(dk_directory "$project")
case "$program_configuration" in
    Release) dk_debug_build=no mark="" ;;
    Debug) dk_debug_build=yes mark=-debug ;;
    *) dk_die "--configuration is Release or Debug" ;;
esac
arches=$(dk_arch_list "$arch_option")
dk_require_tool clang "LLVM"
dk_require_tool ld.lld "LLVM's lld"

dk_read_project "$project" "$program_configuration"
case "$dk_kind" in
    App) name=$(printf '%s' "$dk_assembly" | tr '[:upper:]' '[:lower:]') ;;
    Driver) [ -z "$version" ] || dk_die "a driver's version is in its [Driver] attribute, not in --version"
            name="" ;;
    *) dk_die "only an app or a driver can be packaged, and $project has the kind '$dk_kind'" ;;
esac

dk_info "compiling $dk_assembly to IL"
for library in src/Corlib src/User/Runtime; do
    dotnet build "$dk_repo_root/$library" --nologo --verbosity quiet -c "$configuration" || dk_die "C# build failed for $library"
done
dotnet build "$project" --nologo --verbosity quiet -c "$program_configuration" || dk_die "C# build failed for $project"
il="$project/bin/$program_configuration/net11.0/$dk_assembly.dll"
[ -f "$il" ] || dk_die "the project did not make $il"
dk_build_tool Sign "the signing tool"
if [ "$dk_kind" = Driver ]; then dk_build_tool DriverManifest "the driver manifest tool"; fi
if grep -qx arm64 <<<"$arches"; then dk_build_tool CortexA53 "the tool for the Cortex-A53's errata"; fi
ilc=$(dk_ilc_path)

# dk_inputs <arch> <jit>: one line that differs whenever the image would: everything it is made of, and what makes it.
dk_inputs() {
    local file
    {
        printf '%s %s %s\n' "$1" "$program_configuration" "$ilc"
        for file in "$(dirname "$il")"/*.dll "$corlib_dll" "$runtime_dll" "$dk_repo_root/tools/CortexA53/bin/$configuration/net11.0/dk-a53.dll" ${2:+"$2"} \
            "$dk_repo_root"/build/lib/{arch,ilc,link,programs}.sh "$dk_repo_root/src/User/Runtime/$(dk_hal_dir "$1")"/*.S "$dk_repo_root"/src/User/Runtime/Common/*.S \
            "$dk_repo_root/src/Kernel/Hal/$(dk_hal_dir "$1")"/*.S; do
            [ ! -f "$file" ] || printf '%s %s\n' "$(dk_sha256 "$file")" "$file"
        done
    } > "$3"
}

programs=()
for arch in $arches; do
    # Beside what build.sh makes, so that neither takes the other's: the image in user/, and with all its debug information in symbols/.
    directory="$dk_repo_root/out/$arch/packaged"
    mkdir -p "$directory/user/obj"
    jit=$(dk_clrjit_path "$arch")
    image="$directory/user/$dk_assembly"
    dk_inputs "$arch" "$jit" "$image.inputs.new"
    if [ -f "$image" ] && [ -f "$directory/symbols/$dk_assembly" ] && cmp -s "$image.inputs" "$image.inputs.new"; then
        dk_info "[$arch] $dk_assembly has not changed"
        rm -f "$image.inputs.new"
    else
        rm -f "$image.inputs"
        dk_info "[$arch] compiling $dk_assembly to an ELF object and linking it"
        user_list=$(dk_assemble_user "$arch" "$directory/user/obj/asm")
        mapfile -t user_objects <<< "$user_list"
        dk_compile_program "$ilc" "$arch" "$jit" "$il" "$image" "${user_objects[@]}"
        mv "$image.inputs.new" "$image.inputs"
    fi

    if [ "$dk_kind" = Driver ]; then
        dk_driver_manifest "$arch" "$il" "$image"
        name=$(sed -n 's/^name = //p' "$image.manifest")
        version=$(sed -n 's/^version = //p' "$image.manifest")
    else
        dk_app_manifest "$il" "$image.manifest"
    fi
    case "$name" in
        ''|.*|*.|*[!a-z0-9._-]*) dk_die "'$name' cannot be a package's name: small letters, digits, '-', '_' and '.' inside it" ;;
    esac
    dk_sign_program "$dk_kind" "$name" "$il" "$image"
    programs+=("$arch=$image")
done

version=${version:-$dk_version}
[[ "$version" =~ ^(0|[1-9][0-9]{0,8})(\.(0|[1-9][0-9]{0,8})){2}$ ]] || dk_die "the version '$version' is not three numbers: set the project's Version, or give --version"
output="${output:-$project/bin/$name-$version$mark.dkpkg}"
[ ! -d "$project/resources" ] || programs+=("resources=$project/resources")
[ -z "$mark" ] || programs+=(--debug-build)
mkdir -p "$(dirname "$output")"
dotnet "$dk_sign" package "$output" "$name" "$version" "${programs[@]}" || dk_die "packaging $name failed"
dk_info "$output"
