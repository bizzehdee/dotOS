# Building the EFI System Partition tree and the bootable GPT disk images, without elevated rights.

# The ESP partition: starts at 1 MiB (sector 2048) and is 2 MiB shorter than the disk, which
# leaves room for GPT's backup header at the end. The disks for people have room for two systems (#166).
dk_disk_size_mib=128
dk_people_disk_size_mib=256
dk_esp_first_sector=2048
dk_esp_offset_bytes=$((dk_esp_first_sector * 512))

# The deliberate faults and stress runs the kernel runs when its command line holds dk.test-scenario=<name>
# (src/Kernel/Core/Boot/TestScenario.cs). build.sh makes out/disk-test-<name>.img for each.
dk_test_scenarios="page-fault write-code execute-data invalid-instruction fail-fast frame-stress map-stress cache-modes heap-stress heap-overrun heap-double-free ownership free-reserved runtime bad-cast array-store throw stack-overrun write-cookie write-code-alias fp-trap tick serial-receive spinlock spinlock-unmasked threads preempt stack-overflow smp smp-panic cpu-hot-plug idle-states sleep topology numa sched-busy sched-groups sched-latency sched-rt sched-affinity sched-tickless sched-turns sched-sleepers user-threads user-faults program-tables signed-returns user-syscalls init init-crash syscall-fuzz syscall-fuzz-random user-caps user-revoke user-ipc ipc-pingpong ipc-pingpong-deferred user-lend user-lend-exit user-peer-died user-kill user-kill-storm user-kill-lend user-kill-chain user-notify user-irq user-memory user-thread-create user-spawn user-quota user-exception user-suspend user-futex user-runtime user-suspend-stress user-kill-suspended user-bcl user-ipc-generated user-app user-exceptions user-tasks user-tasks-speed user-gc user-gc-speed user-gc-stress user-gc-stress-long name hardware dma user-ioports driver-sdk subsystems devices buses drivers supervision core-loss log-config debug shell desktop sharing storage volumes hot-plug file-hot-plug files fat system network network-stack network-app network-speed"

# The scenarios that also run with the kernel tests as a debug build (#200), from out/disk-test-<name>-debug.img: what the user runtime does must not hang on ILC's optimiser.
dk_debug_scenarios="user-runtime user-bcl user-exceptions user-tasks user-gc"

# Where the image's kernels are. Those of a system that is installed later are in a directory of its version beside it (#166).
dk_image_system=EFI/dotOS/image

# dk_build_esp <esp dir> <limine loader dir> <initrd> <arch>...: the files an image's ESP holds, with that file of out/<arch> as its initrd.
dk_build_esp() {
    local esp="$1" loaders="$2" initrd="$3"
    shift 3
    rm -rf "$esp"
    # Where a new system goes (#166) is there from the beginning: near the other in /EFI, since only then can the two change places.
    mkdir -p "$esp/EFI/BOOT" "$esp/EFI/PREVIOUS"
    local arch
    for arch in "$@"; do
        cp "$loaders/$(dk_efi_loader "$arch")" "$esp/EFI/BOOT/"
        mkdir -p "$esp/$dk_image_system/$(dk_limine_arch "$arch")"
        cp "$dk_repo_root/out/$arch/kernel.elf" "$esp/$dk_image_system/$(dk_limine_arch "$arch")/kernel.elf"
        cp "$dk_repo_root/out/$arch/$initrd" "$esp/$dk_image_system/$(dk_limine_arch "$arch")/initrd.tar"
    done
    # The drivers that are not in an initrd (#80), as build.sh left them.
    for arch in "$@"; do
        local driver
        for driver in "$dk_repo_root/out/$arch/drivers"/*.tar; do
            [ -e "$driver" ] || continue
            mkdir -p "$esp/System/Drivers/$(basename "$driver" .tar)/$arch"
            cp "$driver" "$esp/System/Drivers/$(basename "$driver" .tar)/$arch/000001.tar"
        done
    done
    cp "$loaders/LICENSE" "$esp/EFI/BOOT/LIMINE-LICENSE"
    # The console's font (#94) asks that its licence comes with it.
    cp "$dk_repo_root/src/User/Subsystems/Display/SPLEEN-LICENSE" "$esp/EFI/BOOT/SPLEEN-LICENSE"
    # As that of windows does (#96), and build.sh put it there.
    cp "$dk_repo_root/out/fonts/LICENSE" "$esp/EFI/BOOT/DEJAVU-LICENSE"
}

# How long the boot menu waits for a key before it starts the first entry.
dk_menu_seconds=2

# dk_limine_config <esp dir> <kernel command line> <seconds> [previous]: limine.conf, with entries for each architecture in the ESP tree; with
# the last also for the system in /EFI/PREVIOUS.
dk_limine_config() {
    local template="$dk_repo_root/build/limine.conf.in" arch name
    sed -e "/^# ---/,\$d" -e "s|@SECONDS@|$3|" "$template"
    for arch in x64 arm64 riscv64; do
        name=$(dk_limine_arch "$arch")
        [ -e "$1/$dk_image_system/$name/kernel.elf" ] || continue
        sed -e "1,/^# ---/d" -e "/^# ===/,\$d" -e "s|@CMDLINE@|$2|" -e "s|@SYSTEM@|/$dk_image_system/$name|" -e "s|@ARCH@|$name|" "$template"
        [ "${4:-}" != previous ] || sed -e "1,/^# ===/d" -e "s|@ARCH@|$name|" -e "s|@LOADER@|$(dk_efi_loader "$arch")|" "$template"
    done
}

# dk_build_system_package <esp dir> <version> <kernel command line> <output package> [<seconds> [<line>]]: that tree as a package that `pkg install`
# takes (#166). It needs $dk_sign. The line comes first in its limine.conf.
dk_build_system_package() {
    local config="$4.limine.conf"
    { [ -z "${6:-}" ] || printf '%s\n' "$6"; dk_limine_config "$1" "$3" "${5:-$dk_menu_seconds}" previous; } > "$config"
    dotnet "$dk_sign" system "$4" "$2" "$1" "$config" || dk_die "packaging the system $2 failed"
    rm -f "$config"
}

# dk_build_disk <esp dir> <kernel command line> <output image> [<seconds>] [sealed [<line>]]: a GPT disk with one FAT32 ESP holding
# the ESP tree and a limine.conf with the given command line, whose menu waits that long; without them not at all. A sealed
# one starts with Secure Boot (#106), and starts nothing that was changed. It needs $dk_sign. The line comes first in its limine.conf.
dk_build_disk() {
    local esp="$1" cmdline="$2" image="$3" seconds="${4:-0}" sealed="${5:-}" first_line="${6:-}"
    local scratch="$image.part" esp_sectors=$(((dk_disk_size_mib - 2) * 2048))
    rm -f "$scratch"
    dd if=/dev/zero of="$scratch" bs=1048576 count=0 seek="$dk_disk_size_mib" 2>/dev/null \
        || dk_die "creating $scratch failed"
    sgdisk --clear \
        --new=1:"$dk_esp_first_sector":+"$esp_sectors" --typecode=1:ef00 \
        --change-name=1:"EFI system partition" "$scratch" >/dev/null \
        || dk_die "partitioning $scratch failed"

    # mtools addresses the partition as <image>@@<byte offset>, and -T bounds the file system to it.
    local partition="$scratch@@$dk_esp_offset_bytes"
    export MTOOLS_SKIP_CHECK=1
    mformat -i "$partition" -F -T "$esp_sectors" -v DOTOS :: \
        || dk_die "formatting the ESP in $scratch failed"
    mcopy -i "$partition" -s -Q "$esp"/* :: \
        || dk_die "copying the ESP tree into $scratch failed"

    local config="$scratch.limine.conf"
    { [ -z "$first_line" ] || printf '%s\n' "$first_line"; dk_limine_config "$esp" "$cmdline" "$seconds"; } > "$config"
    if [ -n "$sealed" ]; then
        dotnet "$dk_sign" seal "$esp" "$config" "$scratch.sealed" || dk_die "sealing $image failed"
        mv "$scratch.sealed/limine.conf" "$config"
        mcopy -i "$partition" -o -Q "$scratch.sealed"/BOOT*.EFI ::/EFI/BOOT/ \
            && mcopy -i "$partition" -Q "$scratch.sealed/secure-boot.cer" ::/EFI/dotOS/ \
            || dk_die "copying the signed loaders into $scratch failed"
        rm -r "$scratch.sealed"
    fi
    mcopy -i "$partition" -Q "$config" ::/EFI/BOOT/limine.conf \
        || dk_die "copying limine.conf into $scratch failed"
    rm -f "$config"
    mv "$scratch" "$image"
}

# dk_debug_disk <image> <output image> <arch>...: the image with out/<arch>/initrd-debug.tar in place of each initrd.
dk_debug_disk() {
    local image="$1" output="$2" scratch="$2.part" arch
    shift 2
    export MTOOLS_SKIP_CHECK=1
    cp "$image" "$scratch" || dk_die "copying $image failed"
    for arch in "$@"; do
        mcopy -i "$scratch@@$dk_esp_offset_bytes" -o -Q "$dk_repo_root/out/$arch/initrd-debug.tar" "::/$dk_image_system/$(dk_limine_arch "$arch")/initrd.tar" \
            || dk_die "changing the initrd in $output failed"
    done
    mv "$scratch" "$output"
}

# dk_fix_kernel_address <image>: turns KASLR off in a disk image, so a debugger finds the kernel where kernel.elf says (#105).
# Loaders without a seal go in, since those of a sealed image take only the limine.conf that they had.
dk_fix_kernel_address() {
    local partition="$1@@$dk_esp_offset_bytes" config="$1.limine.conf"
    export MTOOLS_SKIP_CHECK=1
    { mtype -i "$partition" ::/EFI/BOOT/limine.conf | sed 's/kaslr: yes/kaslr: no/' > "$config" \
        && mcopy -i "$partition" -o -Q "$config" ::/EFI/BOOT/limine.conf \
        && mcopy -i "$partition" -o -Q "$dk_repo_root/out/esp/EFI/BOOT"/BOOT*.EFI ::/EFI/BOOT/; } || dk_die "changing limine.conf in $1 failed"
    rm -f "$config"
}

# dk_build_initrd <output.tar> <file>...: the initrd Limine loads as a module (#30): a ustar archive of the files
# given, by their base names, or by the path after "::" in "<file>::<member>" (a driver package's
# drivers/<name>/..., #50), with fixed owners, modes and times so the same inputs give the same bytes.
dk_build_initrd() {
    local output="$1"
    shift
    local staging
    staging=$(mktemp -d)
    local entry file member
    for entry in "$@"; do
        file=${entry%%::*}
        member=$(basename "$file")
        [ "$entry" = "$file" ] || member=${entry#*::}
        case "$member" in
            /*|*..*) rm -rf "$staging"; dk_die "initrd member '$member' must be a relative path without '..'" ;;
        esac
        mkdir -p "$staging/$(dirname "$member")"
        cp "$file" "$staging/$member"
    done
    local -a names
    mapfile -t names < <(cd "$staging" && find . -type f | sed 's|^\./||' | LC_ALL=C sort)
    tar --format=ustar --owner=0 --group=0 --numeric-owner --mtime=@0 --mode=0555 \
        -C "$staging" -cf "$output" "${names[@]}" \
        || { rm -rf "$staging"; dk_die "building $output failed"; }
    rm -rf "$staging"
}
