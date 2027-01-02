#!/usr/bin/env bash
# Packs the SDK (#47, plan §16) into a local package source: DotOS.Sdk, DotOS.Sdk.Testing, DotOS.Templates
# and the dk tool, all at one version. Apps outside the tree restore from it (`dotnet new dk-app --Feed <dir>`, or a
# nuget.config naming it).
#
# usage: pack.sh [--version V] [--output DIR]     (defaults: the version in sdk/Directory.Build.props, out/packages)
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"

usage() {
    printf 'usage: %s [--version V] [--output DIR]\n' "$(basename "$0")"
}

version=""
output="$dk_repo_root/out/packages"
while [ $# -gt 0 ]; do
    case "$1" in
        --version) [ $# -ge 2 ] || dk_die "--version needs a value"; version="$2"; shift 2 ;;
        --output) [ $# -ge 2 ] || dk_die "--output needs a value"; output="$2"; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; dk_die "unknown option '$1'" ;;
    esac
done
if [ -z "$version" ]; then
    version=$(dotnet msbuild "$dk_repo_root/sdk/DotOS.Sdk" -nologo -getProperty:Version) \
        || dk_die "could not read the version from sdk/Directory.Build.props"
fi
# The version is written into files and package names: a NuGet version, nothing else.
case "$version" in
    ''|*[!A-Za-z0-9.+-]*|[!0-9]*) dk_die "--version must be a NuGet version such as 0.8.0 or 0.8.0-dev.1" ;;
esac
mkdir -p "$output"
output=$(dk_directory "$output")

configuration=Release
dk_info "building what the SDK carries"
for project in src/Corlib.Safe src/User/Runtime src/User/Interfaces src/User/Crypto src/User/Tls src/User/Api src/User/Gui src/User/Sdk.Drivers tools/Analyzers tools/IpcGenerator; do
    dotnet build "$dk_repo_root/$project" --nologo --verbosity quiet -c "$configuration" || dk_die "C# build failed for $project"
done

# The templates take the package version as their default and the tests' xunit version (tests/Directory.Packages.props).
xunit_version=$(sed -n 's/.*PackageVersion Include="xunit.v3" Version="\([^"]*\)".*/\1/p' "$dk_repo_root/tests/Directory.Packages.props")
[ -n "$xunit_version" ] || dk_die "no xunit.v3 version in tests/Directory.Packages.props"
staging=$(dk_full_path "$(mktemp -d)")
trap 'rm -rf "$staging"' EXIT
cp -R "$dk_repo_root/sdk/templates/." "$staging/"
find "$staging" -type f -exec sed -i -e "s/DK_PACKED_VERSION/$version/g" -e "s/DK_XUNIT_VERSION/$xunit_version/g" {} +

for project in sdk/DotOS.Sdk sdk/DotOS.Sdk.Testing sdk/DotOS.Templates tools/Dk; do
    dk_info "packing $project $version"
    dotnet pack "$dk_repo_root/$project" --nologo --verbosity quiet -c "$configuration" -o "$output" \
        -p:Version="$version" -p:DkTemplatesDir="$staging/" || dk_die "packing $project failed"
done
# What debugs a project in VS Code (#210), as a file to install: code --install-extension.
extension="$dk_repo_root/.vscode/extensions/dotos-debug"
extension_version=$(sed -n 's/^  "version": "\(.*\)",$/\1/p' "$extension/package.json")
dk_info "packing the VS Code extension $extension_version"
dotnet run --file "$dk_repo_root/build/tools/Vsix.cs" -- "$extension" "$dk_repo_root/LICENSE" "$output/dotos-debug-$extension_version.vsix" || dk_die "packing the VS Code extension failed"
dk_info "packages in $output"
