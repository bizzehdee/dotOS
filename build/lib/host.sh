# What differs between the machines that dotOS is built on (#209). Every script reads this first, with $dk_repo_root set.
#
# Linux, and WSL, which is one. macOS, with the GNU tools and LLVM of Homebrew. Windows, with MSYS2: its bash and its tools know paths such as /c/x, those of
# Windows such as C:/x. Everything here keeps to the second form, which both take.

if [ "${BASH_VERSINFO[0]}" -lt 4 ] || { [ "${BASH_VERSINFO[0]}" -eq 4 ] && [ "${BASH_VERSINFO[1]}" -lt 4 ]; }; then
    printf 'error: this is bash %s, and the scripts need 4.4 or later; on macOS: brew install bash\n' "$BASH_VERSION" >&2
    exit 1
fi

# dk_host_of <what `uname -s` says>: linux, macos or windows.
dk_host_of() {
    case "$1" in
        Linux) printf 'linux' ;;
        Darwin) printf 'macos' ;;
        MSYS_NT*|MINGW*_NT*) printf 'windows' ;;
        *) return 1 ;;
    esac
}

dk_host=$(dk_host_of "$(uname -s)") || { printf 'error: dotOS is built on Linux, macOS and Windows with MSYS2, and not on %s\n' "$(uname -s)" >&2; exit 1; }

# dk_directory <directory>: its full path, which every tool takes.
dk_directory() {
    if [ "$dk_host" = windows ]; then (cd "$1" && pwd -W); else (cd "$1" && pwd); fi
}

# dk_full_path <file or directory>: the same, for something that may be a file or not be there yet.
dk_full_path() {
    if [ "$dk_host" = windows ]; then cygpath -am "$1"; else realpath "$1"; fi
}

case "$dk_host" in
    macos)
        # Under their own names in directories of their own, as macOS has others of those names.
        if command -v brew >/dev/null 2>&1; then
            dk_brew=$(brew --prefix)
            for dk_tools in coreutils/libexec/gnubin findutils/libexec/gnubin gnu-sed/libexec/gnubin gnu-tar/libexec/gnubin llvm/bin lld/bin; do
                [ ! -d "$dk_brew/opt/$dk_tools" ] || PATH="$dk_brew/opt/$dk_tools:$PATH"
            done
            export PATH
        fi ;;
    windows)
        dk_repo_root=$(dk_directory "$dk_repo_root")
        # A tar that takes C:/x for a file on this computer, and not on one called C.
        export TAR_OPTIONS=--force-local
        # mtools' name of an image's root, which is no list of two paths.
        export MSYS2_ARG_CONV_EXCL='::'
        # Programs of Windows end a line with two characters, and the shell would keep the first.
        dotnet() { command dotnet "$@" | tr -d '\r'; }
        # To mtools C: is a drive of its own.
        dk_mtool() {
            local tool="$1" each
            local -a given=()
            shift
            for each in "$@"; do
                case "$each" in [A-Za-z]:/*) each=$(cygpath -u "$each") ;; esac
                given+=("$each")
            done
            command "$tool" "${given[@]}"
        }
        mcopy() { dk_mtool mcopy "$@"; }
        mformat() { dk_mtool mformat "$@"; } ;;
esac
