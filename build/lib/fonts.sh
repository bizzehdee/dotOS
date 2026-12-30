# Fetching the pinned fonts (#96) and checking them before they are used.

. "$dk_repo_root/build/fonts.env"

# Downloads the pinned release into .cache/fonts/<version>/ if needed, verifies it, and puts sans.ttf, mono.ttf and their licence into the
# given directory.
dk_fonts_put() {
    local target="$1"
    local cache_dir="$dk_repo_root/.cache/fonts/$DK_FONTS_VERSION"
    local archive="$cache_dir/$DK_FONTS_ASSET"
    local url="$DK_FONTS_URL_BASE/$DK_FONTS_ASSET"
    local top="${DK_FONTS_ASSET%.tar.bz2}"
    mkdir -p "$cache_dir" "$target"

    if [ ! -f "$archive" ]; then
        dk_info "downloading the fonts DejaVu $DK_FONTS_VERSION" >&2
        command -v curl >/dev/null 2>&1 || dk_die "curl is needed to download the fonts"
        curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 \
            --output "$archive.part" "$url" \
            || { rm -f "$archive.part"; dk_die "downloading $url failed"; }
        mv "$archive.part" "$archive"
    fi

    # Checked on every build, not only after a download, so a cached archive that changed is caught.
    local actual
    actual=$(dk_sha256 "$archive")
    if [ "$actual" != "$DK_FONTS_SHA256" ]; then
        dk_die "$archive has SHA-256 $actual, but build/fonts.env pins $DK_FONTS_SHA256. Refusing to use it. Delete the file to download it again."
    fi

    command -v bzip2 >/dev/null 2>&1 || dk_die "bzip2 is needed to unpack the fonts"
    tar -xjf "$archive" -C "$cache_dir" "$top/LICENSE" "$top/ttf/DejaVuSans.ttf" "$top/ttf/DejaVuSansMono.ttf" \
        || dk_die "unpacking $archive failed"
    cp "$cache_dir/$top/ttf/DejaVuSans.ttf" "$target/sans.ttf"
    cp "$cache_dir/$top/ttf/DejaVuSansMono.ttf" "$target/mono.ttf"
    cp "$cache_dir/$top/LICENSE" "$target/LICENSE"
}
