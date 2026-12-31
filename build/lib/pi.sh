# The Raspberry Pi's kernel8.img (#128) and its card (#129), and what its boards need from a pinned release of raspberrypi/firmware.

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

# The card (#129): 128 MiB, a power of two as QEMU wants it, with one FAT32 partition from 1 MiB to the end.
dk_pi_card_sectors=262144
dk_pi_card_first_sector=2048

# dk_build_pi_card <firmware's directory> <directory of kernel8.img> <system image> <output image>: the microSD card that starts a Raspberry Pi.
# Its command line names the first partition of the system image, which goes on another disk.
dk_build_pi_card() {
    local firmware="$1" ours="$2" system="$3" image="$4"
    local scratch="$image.part" staging pinned volume sectors=$((dk_pi_card_sectors - dk_pi_card_first_sector))
    volume=$(sgdisk --info=1 "$system" | sed -n 's/^Partition unique GUID: //p')
    [ -n "$volume" ] || dk_die "$system has no partition for the Raspberry Pi to start the system from"
    staging=$(mktemp -d)
    for pinned in $DK_PI_FILES; do
        cp "$firmware/${pinned%%=*}" "$staging/" || dk_die "copying ${pinned%%=*} failed"
    done
    # The same board under the other name that it has had: which of them the firmware asks for is not written down.
    cp "$staging/bcm2710-rpi-zero-2-w.dtb" "$staging/bcm2710-rpi-zero-2.dtb"
    cp "$ours/kernel8.img" "$ours/initrd.tar" "$staging/" || dk_die "copying the Raspberry Pi's kernel8.img failed"
    cp "$dk_repo_root/build/pi-config.txt" "$staging/config.txt"
    printf 'dk.system=%s\n' "$volume" > "$staging/cmdline.txt"

    rm -f "$scratch"
    dd if=/dev/zero of="$scratch" bs=512 count=0 seek="$dk_pi_card_sectors" 2>/dev/null || dk_die "creating $scratch failed"
    # The MBR has no code. One entry: FAT32 by sector number (0x0C), its first sector and its length, then the signature. Nothing uses the old geometry.
    { printf '\x00\xfe\xff\xff\x0c\xfe\xff\xff'; dk_little_endian "$dk_pi_card_first_sector"; dk_little_endian "$sectors"; } \
        | dd of="$scratch" bs=1 seek=446 conv=notrunc 2>/dev/null \
        && printf '\x55\xaa' | dd of="$scratch" bs=1 seek=510 conv=notrunc 2>/dev/null || dk_die "partitioning $scratch failed"
    local partition="$scratch@@$((dk_pi_card_first_sector * 512))"
    export MTOOLS_SKIP_CHECK=1
    mformat -i "$partition" -F -T "$sectors" -h 255 -s 63 -H "$dk_pi_card_first_sector" -v DOTOSBOOT :: || dk_die "formatting $scratch failed"
    mcopy -i "$partition" -Q "$staging"/* :: || dk_die "copying the files onto $scratch failed"
    rm -r "$staging"
    mv "$scratch" "$image"
}

# dk_little_endian <number>: its four bytes, the lowest first.
dk_little_endian() {
    local i
    for i in 0 8 16 24; do
        # shellcheck disable=SC2059 # the byte is the format
        printf "\\x$(printf '%02x' $(($1 >> i & 255)))"
    done
}
