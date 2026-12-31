# The Raspberry Pi's kernel8.img (#128), and what its boards need from a pinned release of raspberrypi/firmware.

. "$dk_repo_root/build/pi.env"

# dk_build_pi_shim <ilc> <corlib.dll> <configuration> <directory of kernel.elf>: compiles src/Boot/PiShim and links it around that kernel,
# into kernel8.elf (for a debugger) and kernel8.img there.
dk_build_pi_shim() {
    local ilc="$1" corlib="$2" configuration="$3" output="$4"
    local source="$dk_repo_root/src/Boot/PiShim" objects="$4/obj/pi"
    dotnet build "$source" --nologo --verbosity quiet -c "$configuration" || dk_die "C# build failed for the Raspberry Pi's boot shim"
    mkdir -p "$objects"
    dk_ilc_compile "$ilc" arm64 "$source/bin/$configuration/net11.0/DotOS.PiShim.dll" "$corlib" "$objects/shim.o"
    # The panic reads the kernel's symbols from the file, and nothing its debugging information.
    llvm-objcopy --strip-debug "$output/kernel.elf" "$objects/kernel.elf" || dk_die "stripping kernel.elf failed"
    clang --target="$(dk_clang_target arm64)" -c -g -nostdinc -Werror -I "$dk_repo_root/src/Kernel/Hal/Arm64" \
        -DKERNEL_FILE="\"$objects/kernel.elf\"" -o "$objects/entry.o" "$source/Entry.S" || dk_die "assembling the Raspberry Pi's boot shim failed"
    local shared
    for shared in Common/StackCookie Arm64/CortexA53Veneers; do
        clang --target="$(dk_clang_target arm64)" -c -g -nostdinc -Werror -o "$objects/$(basename "$shared").o" "$dk_repo_root/src/Kernel/Hal/$shared.S" \
            || dk_die "assembling $shared.S failed"
    done
    ld.lld -nostdlib -pie --no-dynamic-linker -z notext -z rodynamic -z max-page-size=4096 -z noexecstack \
        --orphan-handling=error --fatal-warnings -T "$source/PiShim.ld" -o "$output/kernel8.elf" \
        "$objects/shim.o" "$objects/entry.o" "$objects/StackCookie.o" "$objects/CortexA53Veneers.o" || dk_die "linking kernel8.elf failed"
    dk_fix_cortex_a53 arm64 "$output/kernel8.elf"
    llvm-objcopy -O binary "$output/kernel8.elf" "$output/kernel8.img" || dk_die "making kernel8.img failed"
}

# dk_pi_fetch: downloads the pinned files into .cache/pi/<version>/ if needed, verifies them, and prints that directory.
dk_pi_fetch() {
    local cache_dir="$dk_repo_root/.cache/pi/$DK_PI_VERSION" pinned name url actual
    mkdir -p "$cache_dir"
    for pinned in $DK_PI_FILES; do
        name=${pinned%%=*}
        url="$DK_PI_URL_BASE/$DK_PI_COMMIT/boot/$name"
        if [ ! -f "$cache_dir/$name" ]; then
            dk_info "downloading $name of raspberrypi/firmware $DK_PI_VERSION" >&2
            command -v curl >/dev/null 2>&1 || dk_die "curl is needed to download the Raspberry Pi's files"
            curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 --output "$cache_dir/$name.part" "$url" \
                || { rm -f "$cache_dir/$name.part"; dk_die "downloading $url failed"; }
            mv "$cache_dir/$name.part" "$cache_dir/$name"
        fi

        # Checked on every build, not only after a download, so a cached file that changed is caught.
        actual=$(dk_sha256 "$cache_dir/$name")
        [ "$actual" = "${pinned#*=}" ] \
            || dk_die "$cache_dir/$name has SHA-256 $actual, but build/pi.env pins ${pinned#*=}. Refusing to use it. Delete the file to download it again."
    done
    printf '%s\n' "$cache_dir"
}
