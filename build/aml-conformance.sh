#!/usr/bin/env bash
# Prepares ACPICA's test suite for tests/Host's AmlConformanceTests (#62):
#   build/aml-conformance.sh <ACPICA source tree>/tests/aslts <output directory>
#   DK_AML_CONFORMANCE=<output directory> dotnet test --project tests/Host -c Release
# Compiles every runnable module for 32-bit and 64-bit integers, with and without iasl's optimizations, and records what
# ACPICA's own interpreter gives for it. Needs iasl and acpiexec (Debian and Ubuntu: acpica-tools; Fedora: acpica-tools).
# The suite is not in the repository: research/index.md says where it is.
set -euo pipefail

if [ $# -ne 2 ] || [ ! -d "$1/src/runtime/collections" ]; then
    echo "usage: $0 <ACPICA source tree>/tests/aslts <output directory>" >&2
    exit 2
fi
for tool in iasl acpiexec; do
    command -v "$tool" >/dev/null || { echo "$tool is not installed (package acpica-tools)" >&2; exit 2; }
done
mkdir -p "$2"
modules=$(cd "$1/src/runtime/collections" && pwd)
output=$(cd "$2" && pwd)

# One module in one mode: <name>.aml, <name>.txt with acpiexec's output, <name>.log with the compiler's.
prepare() {
    local module=$1 bits=$2 optimize=$3
    local name=$bits${optimize:+-o}-${module//\//_}
    # -cr and -vw: rules on what a device should have, which the suite breaks on purpose. -f for the module of bad code.
    local -a flags=(-cr -ve -vw 6022 -vw 6141 -vw 6142 -vw 6152 -vw 6163)
    [ -n "$optimize" ] || flags+=(-oa)
    [ "$bits" = 64 ] || flags+=(-r 1)
    [ "$module" != complex/badasl ] || flags+=(-f)
    # Many modules check that the compiler refuses bad code, and make no table.
    iasl "${flags[@]}" -p "$output/$name" "$modules/$module/MAIN.asl" > "$output/$name.log" 2>&1 || true
    [ -f "$output/$name.aml" ] || return 0
    (cd "$output" && timeout 100 acpiexec -ef -el -to 60 -b"execute MAIN" "$name.aml" > "$name.txt" 2>&1 < /dev/null) || true
}
export -f prepare
export modules output

rm -f "$output"/*.aml "$output"/*.txt "$output"/*.log
# The FULL modules hold the same tests again.
(cd "$modules" && find . -name MAIN.asl -not -path '*/FULL/*' -printf '%h\n') | sed 's|^\./||' | sort \
    | while read -r module; do
        for bits in 32 64; do printf '%s\0%s\0%s\0' "$module" "$bits" "" "$module" "$bits" 1; done
    done | xargs -0 -n 3 -P "$(nproc)" bash -c 'prepare "$@"' _
echo "$(find "$output" -name '*.aml' | wc -l) tables in $output"
