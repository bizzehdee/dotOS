# Progress and error output for the build scripts.

dk_info() {
    printf '==> %s\n' "$*"
}

dk_die() {
    printf 'error: %s\n' "$*" >&2
    exit 1
}
