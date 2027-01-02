# Progress and error output for the build scripts.

dk_info() {
    printf '==> %s\n' "$*"
}

dk_die() {
    printf 'error: %s\n' "$*" >&2
    exit 1
}

# dk_require_tool <command> <what provides it>: stops with an explanation if <command> is not on PATH.
dk_require_tool() {
    type -P "$1" >/dev/null || dk_die "'$1' not found on PATH; install $2 (build/doctor.sh lists every tool and its package)"
}
