# Fetching Mozilla's pinned list of authorities (#93) and checking it before it is used.

. "$dk_repo_root/build/roots.env"

# Downloads the pinned list into .cache/roots/<version>/ if needed, verifies it, and prints its path.
dk_roots_fetch() {
    local cache_dir="$dk_repo_root/.cache/roots/$DK_ROOTS_VERSION"
    local list="$cache_dir/certdata.txt"
    local url="$DK_ROOTS_URL_BASE/$DK_ROOTS_VERSION/$DK_ROOTS_PATH"
    mkdir -p "$cache_dir"

    if [ ! -f "$list" ]; then
        dk_info "downloading the list of authorities of $DK_ROOTS_VERSION" >&2
        command -v curl >/dev/null 2>&1 || dk_die "curl is needed to download the list of authorities"
        curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 \
            --output "$list.part" "$url" \
            || { rm -f "$list.part"; dk_die "downloading $url failed"; }
        mv "$list.part" "$list"
    fi

    # Checked on every build, not only after a download, so a cached list that changed is caught.
    local actual
    actual=$(dk_sha256 "$list")
    if [ "$actual" != "$DK_ROOTS_SHA256" ]; then
        dk_die "$list has SHA-256 $actual, but build/roots.env pins $DK_ROOTS_SHA256. Refusing to use it. Delete the file to download it again."
    fi

    printf '%s\n' "$list"
}
