#!/usr/bin/env bash
# Boots a built disk image under QEMU with UEFI firmware; the serial console is this terminal.
# QEMU's exit status is passed through: 33 means the kernel ended QEMU after a successful test boot.
#
# usage: run.sh --arch x64|arm64|riscv64 [--machine raspi3b] [--test | --scenario NAME | --image FILE] [--iommu | --amd-iommu] [--secure-boot] [--gdb-port N] [--deploy-port N] [--debug-port N] [-- extra QEMU arguments]
#   --machine raspi3b  arm64: a Raspberry Pi 3B (#128), which starts out/arm64/kernel8.img as the board's firmware does: no UEFI. --image is its card
#   --test          boot out/disk-test.img, whose command line makes the kernel end QEMU
#   --scenario NAME boot out/disk-test-NAME.img, which also makes the kernel run test scenario NAME
#                   (build/lib/image.sh lists them)
#   --image FILE    boot this disk image, and keep what the system writes to it: a copy, for one run at a time
#   --iommu       give the machine its IOMMU: Intel's on x64, an SMMUv3 on arm64, the RISC-V one on riscv64
#   --amd-iommu   the same with AMD's; x64 only
#   --secure-boot  x64 and arm64: firmware with Secure Boot on, which knows our certificate only. disk.img starts there (#106)
#   --gdb-port N  start QEMU's gdbstub on 127.0.0.1:N and wait for a debugger before running. The kernel is then
#                 where kernel.elf says, not at a random address, except with --image
#   --deploy-port N  give the machine the line that `dk deploy --port N` sends packages on, on 127.0.0.1:N
#   --debug-port N   give it the line that GDB debugs apps on, on 127.0.0.1:N
#
# Firmware comes from QEMU's firmware descriptors (build/tools/FindFirmware.cs). DK_FIRMWARE_CODE and
# DK_FIRMWARE_VARS override them (both together), with DK_FIRMWARE_FORMAT (default raw).
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"
. "$dk_repo_root/build/lib/arch.sh"
. "$dk_repo_root/build/lib/image.sh"

usage() {
    printf 'usage: %s --arch x64|arm64|riscv64 [--machine raspi3b] [--test | --scenario NAME | --image FILE] [--iommu | --amd-iommu] [--secure-boot] [--gdb-port N] [--deploy-port N] [--debug-port N] [-- extra QEMU arguments]\n' "$(basename "$0")"
}

arch=""
machine=""
command_line=""
image_name="disk.img"
image=""
snapshot=on
gdb_port=""
deploy_port=""
debug_port=""
lines=()                    # deploy and debug, in the order given: the machine finds them in any
iommu=0
secure_boot=0
x64_iommu=intel-iommu
extra=()
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch="$2"; shift 2 ;;
        --machine) [ $# -ge 2 ] || dk_die "--machine needs a value"; machine="$2"; shift 2 ;;
        --test) image_name="disk-test.img"; command_line="dk.test-exit"; shift ;;
        --scenario)
            [ $# -ge 2 ] || dk_die "--scenario needs a name"
            # The name becomes part of a path: letters, digits and hyphens only.
            case "$2" in
                ''|*[!a-z0-9-]*) dk_die "--scenario must be lowercase letters, digits and hyphens" ;;
            esac
            image_name="disk-test-$2.img"
            command_line="dk.test-exit dk.test-scenario=$2"
            shift 2
            ;;
        --image) [ $# -ge 2 ] || dk_die "--image needs a file"; image="$2"; snapshot=off; shift 2 ;;
        --iommu) iommu=1; shift ;;
        --secure-boot) secure_boot=1; shift ;;
        --amd-iommu) iommu=1; x64_iommu=amd-iommu,dma-remap=on; shift ;;
        --gdb-port) [ $# -ge 2 ] || dk_die "--gdb-port needs a value"; gdb_port="$2"; shift 2 ;;
        --deploy-port) [ $# -ge 2 ] || dk_die "--deploy-port needs a value"; deploy_port="$2"; lines+=(deploy); shift 2 ;;
        --debug-port) [ $# -ge 2 ] || dk_die "--debug-port needs a value"; debug_port="$2"; lines+=(debug); shift 2 ;;
        --) shift; extra=("$@"); break ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; dk_die "unknown option '$1'" ;;
    esac
done
case "$arch" in
    x64) qemu=qemu-system-x86_64 ;;
    arm64) qemu=qemu-system-aarch64 ;;
    riscv64) qemu=qemu-system-riscv64 ;;
    *) usage >&2; dk_die "--arch must be x64, arm64 or riscv64" ;;
esac
[ "$x64_iommu" = intel-iommu ] || [ "$arch" = x64 ] || dk_die "--amd-iommu is for x64 only"
[ "$secure_boot" = 0 ] || [ -z "$gdb_port" ] || dk_die "--gdb-port boots a changed image, which --secure-boot refuses"
case "$gdb_port" in
    ''|*[!0-9]*) [ -z "$gdb_port" ] || dk_die "--gdb-port must be a number" ;;
esac
case "$deploy_port" in
    ''|*[!0-9]*) [ -z "$deploy_port" ] || dk_die "--deploy-port must be a number" ;;
esac
case "$debug_port" in
    ''|*[!0-9]*) [ -z "$debug_port" ] || dk_die "--debug-port must be a number" ;;
esac

out_dir="$dk_repo_root/out"

# dk_run_qemu <argument>...: runs $qemu as a child whose PID is known, so a signal that stops this script stops QEMU too, and exits with its status.
# <&0 keeps this terminal as QEMU's input; a background job would otherwise get /dev/null.
dk_run_qemu() {
    local status
    "$qemu" "$@" <&0 &
    qemu_pid=$!
    trap 'kill "$qemu_pid" 2>/dev/null || true' INT TERM HUP
    while :; do
        status=0
        wait "$qemu_pid" || status=$?
        # A trapped signal interrupts wait early; keep waiting until QEMU itself has gone.
        kill -0 "$qemu_pid" 2>/dev/null || break
    done
    exit "$status"
}

if [ -n "$machine" ]; then
    [ "$machine" = raspi3b ] && [ "$arch" = arm64 ] || dk_die "--machine is raspi3b, with --arch arm64"
    [ -z "$gdb_port$deploy_port$debug_port" ] && [ "$iommu" = 0 ] && [ "$secure_boot" = 0 ] \
        || dk_die "--machine raspi3b goes with --test, --scenario and --image only"
    dk_require_tool "$qemu" "QEMU"
    [ -f "$out_dir/arm64/kernel8.img" ] || dk_die "$out_dir/arm64/kernel8.img is missing; run build/build.sh --arch arm64 first"
    if [ -n "$image" ]; then
        case "$image" in *,*) dk_die "QEMU takes no comma in an image's path" ;; esac
        [ -f "$image" ] || dk_die "$image is missing"
        extra=(-drive "if=sd,format=raw,file=$image" "${extra[@]}")
        # The shim cannot know which partition the system is on; the first of our own images is.
        dk_require_tool sgdisk "sgdisk"
        system_volume=$(sgdisk --info=1 "$image" 2>/dev/null | sed -n 's/^Partition unique GUID: //p')
        [ -z "$system_volume" ] || command_line="${command_line:+$command_line }dk.system=$system_volume"
    fi
    # QEMU does here what the firmware does on the board: it puts the three into memory, and the command line into the device tree.
    initrd=initrd.tar
    case "$command_line" in dk.test-exit*) initrd=initrd-test.tar ;; esac
    dk_run_qemu -machine raspi3b -kernel "$out_dir/arm64/kernel8.img" -initrd "$out_dir/arm64/$initrd" -dtb "$out_dir/arm64/bcm2710-rpi-3-b.dtb" \
        -append "$command_line" -serial stdio -display none -no-reboot -semihosting "${extra[@]}"
fi

image="${image:-$out_dir/$image_name}"
case "$image" in *,*) dk_die "QEMU takes no comma in an image's path" ;; esac
[ -f "$image" ] || dk_die "$image is missing; run build/build.sh --arch $arch first"
dk_require_tool "$qemu" "QEMU"

if [ -n "${DK_FIRMWARE_CODE:-}" ] || [ -n "${DK_FIRMWARE_VARS:-}" ]; then
    [ -n "${DK_FIRMWARE_CODE:-}" ] && [ -n "${DK_FIRMWARE_VARS:-}" ] \
        || dk_die "set DK_FIRMWARE_CODE and DK_FIRMWARE_VARS together"
    firmware_code="$DK_FIRMWARE_CODE"
    firmware_vars_template="$DK_FIRMWARE_VARS"
    firmware_format="${DK_FIRMWARE_FORMAT:-raw}"
else
    # build.sh compiles the tool; --no-build keeps concurrent runs from compiling it together.
    firmware_kind=()
    [ "$secure_boot" = 0 ] || firmware_kind=(secure-boot)
    firmware=$(dotnet run --no-build --file "$dk_repo_root/build/tools/FindFirmware.cs" -- "$qemu" "$arch" "${firmware_kind[@]}") \
        || dk_die "finding UEFI firmware failed; run build/build.sh first, or set DK_FIRMWARE_CODE and DK_FIRMWARE_VARS"
    mapfile -t firmware_lines <<< "$firmware"
    firmware_code="${firmware_lines[0]}"
    firmware_vars_template="${firmware_lines[1]}"
    firmware_format="${firmware_lines[2]}"
fi

# Each run gets its own copy of the variable store, so runs never share or keep UEFI variables.
mkdir -p "$out_dir/$arch"
firmware_vars=$(mktemp "$out_dir/$arch/efivars.XXXXXX")
debug_image=""
trap 'rm -f "$firmware_vars" ${debug_image:+"$debug_image" "$debug_image.limine.conf"}' EXIT
cp "$firmware_vars_template" "$firmware_vars"
if [ "$secure_boot" = 1 ]; then
    [ "$firmware_format" = raw ] || dk_die "--secure-boot needs raw firmware images, and this one is $firmware_format"
    dotnet "$dk_repo_root/tools/Sign/bin/Release/net11.0/dk-sign.dll" efivars "$firmware_vars_template" "$firmware_vars" \
        || dk_die "no certificate in the firmware's variables; run build/build.sh first"
fi
# QEMU gets the open file, without a name: its space is free once QEMU ends, even when this script is killed and cleans nothing up.
# It opens the file to read before it opens it to write, and takes for each a descriptor that is open just so. A program of Windows takes none.
vars=(-drive "if=pflash,format=$firmware_format,file=$firmware_vars")
if [ "$dk_host" != windows ]; then
    exec 3<> "$firmware_vars" 4< "$firmware_vars"
    rm -f "$firmware_vars"
    vars=(-add-fd fd=3,set=1 -add-fd fd=4,set=1 -drive "if=pflash,format=$firmware_format,file=/dev/fdset/1")
fi

if [ -n "$gdb_port" ] && [ "$snapshot" = on ]; then
    dk_require_tool mcopy "mtools"
    debug_image=$(mktemp "$out_dir/$arch/debug-disk.XXXXXX")
    cp "$image" "$debug_image"
    dk_fix_kernel_address "$debug_image"
    image="$debug_image"
fi

args=(
    -m 1G
    -drive "if=pflash,format=$firmware_format,readonly=on,file=$firmware_code"
    "${vars[@]}"
    # snapshot=on: writes go to a temporary overlay, so concurrent runs can share the image (not with --image).
    -drive "format=raw,file=$image,snapshot=$snapshot"
    -serial stdio
    -display none
    -no-reboot
)
# x64 needs -cpu max for ILC's x86-64-v2 baseline. arm64 uses cortex-a72, an ARMv8.0-A core matching
# ILC's armv8-a baseline; Ubuntu's AAVMF 2025.11 faults during its own startup under QEMU 10.2's -cpu max.
# riscv64 runs OpenSBI (-bios default) under edk2 on rv64, QEMU's RV64GC core with common extensions,
# and acpi=off: with ACPI tables, Ubuntu's edk2 2025.11 gives the boot loader no device tree, which the
# riscv64 kernel reads its CPU's ISA from. arm64 and riscv64 end QEMU through semihosting.
case "$arch" in
    x64) args+=(-machine q35 -cpu max -device isa-debug-exit,iobase=0xf4,iosize=0x04) ;;
    arm64) args+=(-machine virt,gic-version=3 -cpu cortex-a72 -device ramfb -semihosting) ;;
    riscv64)
        args+=(-machine virt,acpi=off -cpu rv64 -bios default -semihosting)
        # QEMU 10.2.1 leaves the IOMMU out of the device tree when the machine has a ramfb.
        [ "$iommu" = 1 ] || args+=(-device ramfb) ;;
esac
if [ "$iommu" = 1 ]; then
    case "$arch" in
        # Without dma-remap QEMU's AMD IOMMU leaves every access as it is.
        x64) args+=(-device "$x64_iommu") ;;
        arm64) args+=(-machine iommu=smmuv3) ;;
        # QEMU's refuses everything from the start, and edk2 does not know it and could read no disk: let it start open.
        riscv64) args+=(-machine iommu-sys=on -global riscv-iommu.off=off) ;;
    esac
fi
if [ "$secure_boot" = 1 ] && [ "$arch" = x64 ]; then
    # The variables can then be written from system management mode only, which this firmware insists on.
    args+=(-machine smm=on -global driver=cfi.pflash01,property=secure,value=on)
fi
if [ -n "$gdb_port" ]; then
    # Loopback only: QEMU's -s shorthand would listen on every interface.
    args+=(-S -gdb "tcp:127.0.0.1:$gdb_port")
fi
# dk_line <name> <port>: a line between this machine and the other, which the system there finds by its name. Loopback only, as above. Whoever reaches
# it still needs the owner's yes in the machine.
dk_line() {
    args+=(-chardev "socket,id=dk$1,host=127.0.0.1,port=$2,server=on,wait=off"
        -device "virtio-serial-pci,id=dk${1}serial,max_ports=2,disable-legacy=on"
        -device "virtserialport,chardev=dk$1,bus=dk${1}serial.0,name=dotos.$1")
}
for line in ${lines[@]+"${lines[@]}"}; do
    case "$line" in deploy) dk_line deploy "$deploy_port" ;; debug) dk_line debug "$debug_port" ;; esac
done

dk_run_qemu "${args[@]}" "${extra[@]}"
