# Fetching the pinned Limine release and checking it before anything is extracted.

. "$dk_repo_root/build/limine.env"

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

# Downloads the pinned asset into .cache/limine/<version>/ if needed, verifies it, extracts the
# UEFI loaders and the licence, and prints the directory that holds them.
dk_limine_fetch() {
    local cache_dir="$dk_repo_root/.cache/limine/$DK_LIMINE_VERSION"
    local archive="$cache_dir/$DK_LIMINE_ASSET"
    local url="$DK_LIMINE_URL_BASE/v$DK_LIMINE_VERSION/$DK_LIMINE_ASSET"
    mkdir -p "$cache_dir"

    if [ ! -f "$archive" ]; then
        dk_info "downloading Limine $DK_LIMINE_VERSION" >&2
        command -v curl >/dev/null 2>&1 || dk_die "curl is needed to download Limine"
        curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 \
            --output "$archive.part" "$url" \
            || { rm -f "$archive.part"; dk_die "downloading $url failed"; }
        mv "$archive.part" "$archive"
    fi

    # Checked on every build, not only after a download, so a cached archive that changed is caught.
    local actual
    actual=$(dk_sha256 "$archive")
    if [ "$actual" != "$DK_LIMINE_SHA256" ]; then
        dk_die "$archive has SHA-256 $actual, but build/limine.env pins $DK_LIMINE_SHA256. Refusing to use it. Delete the file to download it again."
    fi

    # Extracted afresh from the verified archive on every build, so the loaders used are always the
    # ones the hash covers, never files left in the cache.
    local loader_dir="$cache_dir/extracted"
    rm -rf "$loader_dir"
    mkdir -p "$loader_dir"
    tar -xJf "$archive" -C "$loader_dir" --strip-components=1 \
        limine-binary/BOOTX64.EFI limine-binary/BOOTAA64.EFI limine-binary/LICENSE \
        || dk_die "extracting the UEFI loaders from $archive failed"
    printf '%s\n' "$loader_dir"
}
