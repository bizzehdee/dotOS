# Hashing for the pinned downloads and build caches.

# Prints the SHA-256 of a file, with whichever tool the host has.
dk_sha256() {
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$1" | cut -d' ' -f1
    elif command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$1" | cut -d' ' -f1
    else
        dk_die "no SHA-256 tool found (sha256sum or shasum)"
    fi
}
