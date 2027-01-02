# From a program's project to a signed image: what build.sh does for every program of the system and package.sh for one (#198).
# The caller has sourced messages.sh, hash.sh, arch.sh, ilc.sh and link.sh, and set $configuration.

corlib_dll="$dk_repo_root/src/Corlib/bin/$configuration/net11.0/DotOS.Corlib.dll"
runtime_dll="$dk_repo_root/src/User/Runtime/bin/$configuration/net11.0/DotOS.Runtime.dll"
dk_sign="$dk_repo_root/tools/Sign/bin/$configuration/net11.0/dk-sign.dll"
dk_manifest="$dk_repo_root/tools/DriverManifest/bin/$configuration/net11.0/dk-manifest.dll"

# dk_build_tool <directory under tools> <what it is>: a tool of this repository, built when it changed.
dk_build_tool() {
    dotnet build "$dk_repo_root/tools/$1" --nologo --verbosity quiet -c "$configuration" || dk_die "C# build failed for $2"
}

# dk_read_project <project directory> [<configuration>]: what the project says about its program, from one msbuild call that prints JSON.
#   dk_kind, dk_assembly, dk_version   its DotOSKind, AssemblyName and Version
#   dk_app_manifest                    for an app (#58, #59), the lines of its manifest: empty for every default
dk_property() { sed -n "s/.*\"$2\": \"\(.*\)\".*/\1/p" <<<"$1"; }
dk_read_project() {
    local properties pair value settings
    properties=$(dotnet msbuild "$1" -nologo -p:Configuration="${2:-$configuration}" -getProperty:AssemblyName -getProperty:Version -getProperty:DotOSKind -getProperty:DotOSServices \
        -getProperty:DotOSMemoryMiB -getProperty:DotOSThreads -getProperty:DotOSCapabilities -getProperty:DotOSRestart -getProperty:DotOSNetwork -getProperty:DotOSListen -getProperty:DotOSData \
        -getProperty:DotOSSettings) || dk_die "reading the project in $1 failed"
    dk_kind=$(dk_property "$properties" DotOSKind)
    dk_assembly=$(dk_property "$properties" AssemblyName)
    dk_version=$(dk_property "$properties" Version)
    dk_app_manifest=""
    [ "$dk_kind" = App ] || return 0
    for pair in services:DotOSServices memory_mib:DotOSMemoryMiB threads:DotOSThreads \
        capabilities:DotOSCapabilities restart:DotOSRestart network:DotOSNetwork listen:DotOSListen data:DotOSData; do
        value=$(dk_property "$properties" "${pair#*:}")
        [ -z "$value" ] || dk_app_manifest+="${pair%%:*} = $value"$'\n'
    done
    # Its settings (#60): DotOSSettings holds config.<key> = <type> <default> lines, separated by ';'.
    settings=$(dk_property "$properties" DotOSSettings)
    [ -z "$settings" ] || dk_app_manifest+="${settings//;/$'\n'}"$'\n'
}

# dk_compile_program <ilc> <arch> <jit library or ""> <program.dll> <output> <object of the user runtime>...
dk_compile_program() {
    local ilc="$1" arch="$2" jit="$3" il="$4" output="$5" object
    shift 5
    object="$(dirname "$output")/obj/$(basename "$output").o"
    dk_ilc_compile_program "$ilc" "$arch" "$il" "$corlib_dll" "$object" "$jit" "$runtime_dll"
    dk_link_user "$arch" "$output" "$object" "$@"
}

# dk_driver_manifest <arch> <program.dll> <image>: a driver's <image>.manifest (#50), from the attributes in its IL.
dk_driver_manifest() {
    dotnet "$dk_manifest" "$2" "$3.manifest" "$1" || dk_die "no manifest for $(basename "$3")"
}

# dk_sign_program <kind> <name> <program.dll> <image>: <image>.sig, over the image and the manifest beside it, which an app and a driver have.
dk_sign_program() {
    local -a manifest=()
    case "$1" in App|Driver) manifest=(--manifest "$4.manifest") ;; esac
    dotnet "$dk_sign" sign "$4" "$3" "$1" "$2" "${manifest[@]}" || dk_die "signing $2 failed"
}
