#!/usr/bin/env bash
# Builds dotOS for one or every architecture: each kernel.elf, then the disk images, which hold a
# kernel for each architecture built by this run. Output goes to out/ at the repository root.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"
. "$dk_repo_root/build/lib/messages.sh"
. "$dk_repo_root/build/lib/hash.sh"
. "$dk_repo_root/build/lib/arch.sh"
. "$dk_repo_root/build/lib/ilc.sh"
. "$dk_repo_root/build/lib/clrjit.sh"
. "$dk_repo_root/build/lib/pi.sh"
. "$dk_repo_root/build/lib/link.sh"
. "$dk_repo_root/build/lib/limine.sh"
. "$dk_repo_root/build/lib/roots.sh"
. "$dk_repo_root/build/lib/fonts.sh"
. "$dk_repo_root/build/lib/image.sh"

usage() {
    printf 'usage: %s --arch x64|arm64|riscv64|all\n' "$(basename "$0")"
}

arch_option=""
while [ $# -gt 0 ]; do
    case "$1" in
        --arch) [ $# -ge 2 ] || dk_die "--arch needs a value"; arch_option="$2"; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; dk_die "unknown option '$1'" ;;
    esac
done
[ -n "$arch_option" ] || { usage >&2; exit 2; }

configuration=Release
out_dir="$dk_repo_root/out"
mkdir -p "$out_dir"                    # a fresh clone has none (#255)
. "$dk_repo_root/build/lib/programs.sh"
probe_dll="$dk_repo_root/tests/RuntimeHelperProbe/bin/$configuration/net11.0/RuntimeHelperProbe.dll"

arches=$(dk_arch_list "$arch_option")

# Every tool beyond the SDK, checked before the long steps start.
dk_require_tool clang "LLVM"
dk_require_tool ld.lld "LLVM's lld"
dk_require_tool sgdisk "gdisk"
dk_require_tool mformat "mtools"
dk_require_tool mcopy "mtools"

ilc=$(dk_ilc_path)
dk_info "ILCompiler: $ilc"

dk_info "compiling the runtime helper probe to IL"
dotnet build "$dk_repo_root/tests/RuntimeHelperProbe/RuntimeHelperProbe.csproj" --nologo --verbosity quiet \
    -c "$configuration" \
    || dk_die "C# build failed for the runtime helper probe"

# The user programs of the initrds (#30, #32): <name>=<project directory>. Those under tests/ are only in initrd-test.tar (#265). Each project's assembly is called
# <name>, and so is the program in the initrd.
# The in-tree sample app (#47) is one; DK_APPS (`dk image --app`) adds more, as "<name>=<project directory>" pairs.
user_programs="init=src/User/Subsystems/Init test-driver=tests/UserPrograms/TestDriver edu-driver=tests/UserPrograms/EduDriver intx-driver=tests/UserPrograms/IntxDriver acpi-button=src/User/Drivers/Acpi/AcpiButton acpi-battery=src/User/Drivers/Acpi/AcpiBattery acpi-ac=src/User/Drivers/Acpi/AcpiAc acpi-thermal=src/User/Drivers/Acpi/AcpiThermal acpi-events=src/User/Drivers/Acpi/AcpiEvents dt-platform=src/User/Drivers/Bus/DtPlatform pci=src/User/Drivers/Bus/Pci uart16550=src/User/Drivers/Misc/Uart16550 pl011=src/User/Drivers/Misc/Pl011 cmos-rtc=src/User/Drivers/Misc/CmosRtc pl031-rtc=src/User/Drivers/Misc/Pl031Rtc goldfish-rtc=src/User/Drivers/Misc/GoldfishRtc bcm-gpio=src/User/Drivers/Misc/BcmGpio boot-framebuffer=src/User/Drivers/Display/BootFramebuffer ps2=src/User/Drivers/Input/Ps2 boot-clock=src/User/Drivers/Misc/BootClock display=src/User/Subsystems/Display desktop=src/User/Subsystems/Desktop software=src/User/Subsystems/Software picker=src/User/Subsystems/Picker files=src/User/Subsystems/Files settings=src/User/Subsystems/Settings terminal=src/User/Subsystems/Terminal name=src/User/Subsystems/Name process=src/User/Subsystems/Process device=src/User/Subsystems/Device storage=src/User/Subsystems/Storage filesystem=src/User/Subsystems/FileSystem network=src/User/Subsystems/Network network-tests=tests/UserPrograms/NetworkTests network-app=tests/UserPrograms/NetworkApp window-app=tests/UserPrograms/WindowApp permission-app=tests/UserPrograms/PermissionApp gui-app=tests/UserPrograms/GuiApp text-editor=src/User/Apps/TextEditor test-fs=tests/UserPrograms/TestFileSystem file-tests=tests/UserPrograms/FileTests volume-tests=tests/UserPrograms/VolumeTests device-tests=tests/UserPrograms/DeviceTests input=src/User/Subsystems/Input time=src/User/Subsystems/Time console=src/User/Subsystems/Console shell=src/User/Subsystems/Shell fetch=src/User/Apps/Fetch ls=src/User/Apps/Commands/Ls cat=src/User/Apps/Commands/Cat cp=src/User/Apps/Commands/Cp mv=src/User/Apps/Commands/Mv rm=src/User/Apps/Commands/Rm mkdir=src/User/Apps/Commands/Mkdir append=src/User/Apps/Commands/Append ping=src/User/Apps/Commands/Ping package=src/User/Subsystems/Package deploy=src/User/Subsystems/Deploy power=src/User/Subsystems/Power acpi=src/User/Subsystems/Acpi subsystem-tests=tests/UserPrograms/SubsystemTests api-native=src/User/Subsystems/ApiNative name-tests=tests/UserPrograms/NameTests greeter-app=samples/GreeterApp syscall-fuzzer=tests/UserPrograms/SyscallFuzzer kernel-tests=tests/UserPrograms/KernelTests hello-app=samples/HelloApp guess-app=samples/GuessApp stopwatch-app=samples/StopwatchApp count-app=samples/CountApp crash-app=tests/UserPrograms/CrashApp crash-app-plain=tests/UserPrograms/CrashAppPlain log-app=tests/UserPrograms/LogApp log=src/User/Subsystems/Log config=src/User/Subsystems/Config permissions=src/User/Subsystems/Permissions virtio-console=src/User/Drivers/Misc/VirtioConsole xhci=src/User/Drivers/Bus/Xhci usb-hub=src/User/Drivers/Bus/UsbHub usb-hid=src/User/Drivers/Input/UsbHid usb-storage=src/User/Drivers/Block/UsbStorage virtio-net=src/User/Drivers/Net/VirtioNet e1000e=src/User/Drivers/Net/E1000e usb-net=src/User/Drivers/Net/UsbNet microchip-net=src/User/Drivers/Net/MicrochipNet virtio-blk=src/User/Drivers/Block/VirtioBlk nvme=src/User/Drivers/Block/Nvme ahci=src/User/Drivers/Block/Ahci bcm-sdhost=src/User/Drivers/Block/BcmSdHost dwc2=src/User/Drivers/Bus/Dwc2 fat32=src/User/Drivers/Fs/Fat32 ram-fs=src/User/Drivers/Fs/RamFs debug=src/User/Subsystems/Debug debug-app=tests/UserPrograms/DebugApp policy-app=tests/UserPrograms/PolicyApp data-app=tests/UserPrograms/DataApp closing-app=tests/UserPrograms/ClosingApp greedy-app=tests/UserPrograms/GreedyApp tampered-app=tests/UserPrograms/TamperedApp ${DK_APPS:-}"
# Apps that only come as packages (#78), for the tests that install them: compiled and signed as the others, and not in the initrd.
packaged_programs="package-app=tests/UserPrograms/PackageApp"
user_programs="$user_programs $packaged_programs"
# Drivers for what only machines of these architectures have: <name>=<architecture>[,...]. Several services hold a copy of the initrd, so that each MiB in
# it is four or five less for apps.
driver_architectures="bcm-gpio=arm64 bcm-sdhost=arm64 dwc2=arm64 pl011=arm64 dt-platform=arm64,riscv64"
# Each DK_APPS entry is checked here as well as by dk: the name becomes a file name and the directory a path.
declare -A program_seen=()
for program in $user_programs; do
    name=${program%%=*}
    case "$name" in
        ''|[!A-Za-z0-9]*|*[!A-Za-z0-9._-]*) dk_die "program name '$name' must be letters, digits, '.', '_' and '-'" ;;
    esac
    case "${program#*=}" in
        ''|*=*) dk_die "program '$name' needs one project directory" ;;
    esac
    [ -z "${program_seen[$name]:-}" ] || dk_die "two programs are both called '$name'"
    program_seen[$name]=1
done
# A program's project directory: relative to the repository, or absolute (an app outside it, from DK_APPS).
program_dir() {
    case "$1" in
        /*) printf '%s\n' "$1" ;;
        *) printf '%s\n' "$dk_repo_root/$1" ;;
    esac
}

# Each program's kind.
declare -A program_kinds=()
for program in $user_programs; do
    dk_info "compiling ${program%%=*} to IL"
    dotnet build "$(program_dir "${program#*=}")" --nologo --verbosity quiet -c "$configuration" \
        || dk_die "C# build failed for ${program%%=*}"
    dk_read_project "$(program_dir "${program#*=}")"
    program_kinds[${program%%=*}]=$dk_kind
done

# The kernel tests once more, as a debug build (#200).
kernel_tests="$dk_repo_root/tests/UserPrograms/KernelTests"
dk_info "compiling a debug build of kernel-tests to IL"
dotnet build "$kernel_tests" --nologo --verbosity quiet -c Debug || dk_die "C# build failed for the debug build of kernel-tests"

# What keeps two faults of a CPU out of the arm64 images as they are linked (#244).
if grep -qx arm64 <<<"$arches"; then
    dk_info "building the tool for the Cortex-A53's errata"
    dk_build_tool CortexA53 "the tool for the Cortex-A53's errata"
fi

# The signing tool (#45): every program of a safe kind is signed with the build key from the user's data directory, and
# the signature and the public key travel in the initrd beside it.
dk_info "building the signing tool"
dk_build_tool Sign "the signing tool"

# The manifest tool (#50): a Driver-kind program's driver.manifest, from the attributes in its IL.
dk_info "building the driver manifest tool"
dk_build_tool DriverManifest "the driver manifest tool"

# The authorities whose certificates are trusted (#93): Mozilla's pinned list, in the form that the Package subsystem reads.
dk_info "making the list of trusted authorities"
dotnet build "$dk_repo_root/tools/TrustedRoots" --nologo --verbosity quiet -c "$configuration" \
    || dk_die "C# build failed for the tool for trusted authorities"
roots_source=$(dk_roots_fetch) || exit 1
dotnet "$dk_repo_root/tools/TrustedRoots/bin/$configuration/net11.0/dk-roots.dll" "$roots_source" "$out_dir/trusted-roots" \
    || dk_die "making the list of trusted authorities failed"

# What windows write with (#96).
dk_fonts_put "$out_dir/fonts"

# One version of a packaged app for an architecture (#78): the same ELF each time, with a manifest that names the version.
packages_dir="$out_dir/app-packages"
rm -rf "$packages_dir"
mkdir -p "$packages_dir"
dk_package_version() {
    local staged="$packages_dir/$4/$1"
    mkdir -p "$staged"
    cp "$out_dir/$1/user/$2" "$staged/$2"
    dk_app_manifest "$3" "$staged/$2.manifest"
    printf 'config.version = string %s\n' "$4" >> "$staged/$2.manifest"
    dk_sign_program App "$2" "$3" "$staged/$2"
}

# A driver as it is, in another version (#80), signed again; with "changed", its manifest is then not the one that was signed. For the packages
# below.
dk_driver_version() {
    local arch="$1" name="$2" version="$3" how="${4:-}"
    local staged="$packages_dir/$version$how/$arch" il
    il="$(program_dir "$(tr ' ' '\n' <<<"$user_programs" | sed -n "s/^$name=//p")")/bin/$configuration/net11.0/$name.dll"
    mkdir -p "$staged"
    cp "$out_dir/$arch/user/$name" "$staged/$name"
    sed "s/^version = .*/version = $version/" "$out_dir/$arch/user/$name.manifest" > "$staged/$name.manifest"
    dk_sign_program Driver "$name" "$il" "$staged/$name"
    [ -z "$how" ] || sed -i 's/^interfaces = .*/interfaces = IOther/' "$staged/$name.manifest"
}

# The architectures whose kernel this run builds; the disk images hold exactly these.
kernel_arches=""
for arch in $arches; do
    # Empty unless ILC's package lacks a JIT for the architecture (riscv64).
    jit=$(dk_clrjit_path "$arch")

    # The probe records which runtime helpers ILC demands (wiki page Runtime-helpers).
    # It is compiled with the kernel's flags and never linked.
    dk_info "[$arch] compiling the runtime helper probe"
    dk_ilc_compile "$ilc" "$arch" "$probe_dll" "$corlib_dll" "$out_dir/$arch/probe/probe.o" "$jit"

    if ! dk_arch_has_kernel "$arch"; then
        dk_info "[$arch] no kernel yet for this architecture; built the probe only"
        continue
    fi
    kernel_arches="$kernel_arches $arch"

    dk_info "[$arch] compiling C# to IL"
    dotnet build "$dk_repo_root/src/Kernel/DotKernel.Kernel.csproj" --nologo --verbosity quiet \
        -c "$configuration" -p:KernelArch="$arch" \
        || dk_die "C# build failed for $arch"

    dk_info "[$arch] compiling IL to an ELF object"
    kernel_dll="$dk_repo_root/src/Kernel/bin/$arch/$configuration/net11.0/DotKernel.Kernel.dll"
    dk_ilc_compile "$ilc" "$arch" "$kernel_dll" "$corlib_dll" "$out_dir/$arch/obj/kernel.o" "$jit"

    dk_info "[$arch] assembling"
    # One object path per line; read into an array so paths with spaces survive.
    asm_list=$(dk_assemble "$arch" "$out_dir/$arch/obj/asm")
    mapfile -t asm_objects <<< "$asm_list"

    dk_info "[$arch] linking kernel.elf"
    dk_link_kernel "$arch" "$out_dir/$arch/kernel.elf" "$out_dir/$arch/obj/kernel.o" "${asm_objects[@]}"

    # The user programs, Init first (#30), and the initrd that carries them.
    # None of a program that there is no more stays behind.
    mkdir -p "$out_dir/$arch/user"
    mkdir -p "$out_dir/$arch/symbols"
    find "$out_dir/$arch/user" "$out_dir/$arch/symbols" -maxdepth 1 -type f -delete
    user_list=$(dk_assemble_user "$arch" "$out_dir/$arch/user/obj/asm")
    mapfile -t user_objects <<< "$user_list"
    initrd_files=()
    test_files=()
    rm -rf "$out_dir/$arch/drivers"
    mkdir -p "$out_dir/$arch/drivers"
    for program in $user_programs; do
        name=${program%%=*}
        declare -n files=initrd_files
        case "${program#*=}" in tests/*) declare -n files=test_files ;; esac
        case " $driver_architectures " in
            *" $name="*)
                only=" $driver_architectures"
                only=${only#*" $name="}
                case ",${only%% *}," in *",$arch,"*) ;; *) continue ;; esac
                ;;
        esac
        dk_info "[$arch] compiling $name to an ELF object and linking it"
        il="$(program_dir "${program#*=}")/bin/$configuration/net11.0/$name.dll"
        dk_compile_program "$ilc" "$arch" "$jit" "$il" "$out_dir/$arch/user/$name" "${user_objects[@]}"
        case "${program_kinds[$name]}" in
            Driver)
                # A driver package (#50): the manifest from its attributes, one signature over the ELF and the manifest, and,
                # for a boot-start driver, drivers/<name>/ in the initrd (the disk layout less the architecture folder).
                dk_driver_manifest "$arch" "$il" "$out_dir/$arch/user/$name"
                dk_sign_program Driver "$name" "$il" "$out_dir/$arch/user/$name"
                if grep -qx 'boot_start = true' "$out_dir/$arch/user/$name.manifest"; then
                    files+=("$out_dir/$arch/user/$name::drivers/$name/driver.elf"
                        "$out_dir/$arch/user/$name.sig::drivers/$name/driver.elf.sig"
                        "$out_dir/$arch/user/$name.manifest::drivers/$name/driver.manifest")
                else
                    # Any other is on the disk (#80).
                    dotnet "$dk_sign" driver "$out_dir/$arch/drivers/$name.tar" "$name" "$out_dir/$arch/user/$name" || dk_die "no file of $name for the disk"
                fi
                continue
                ;;
        esac
        case " $packaged_programs " in
            *" $name="*)
                dk_package_version "$arch" "$name" "$il" 1.0.0
                dk_package_version "$arch" "$name" "$il" 1.1.0
                continue
                ;;
        esac
        files+=("$out_dir/$arch/user/$name")
        # An app's manifest (#58, #59): <name>.manifest beside it, from its project's properties (empty for every default),
        # which its signature covers, so Process can check both before ApiNative starts it.
        rm -f "$out_dir/$arch/user/$name.manifest"
        if [ "${program_kinds[$name]}" = "App" ]; then
            dk_app_manifest "$il" "$out_dir/$arch/user/$name.manifest"
            files+=("$out_dir/$arch/user/$name.manifest")
            dk_sign_program App "$name" "$il" "$out_dir/$arch/user/$name"
            files+=("$out_dir/$arch/user/$name.sig")
            continue
        fi
        case "${program_kinds[$name]}" in
            Subsystem|Library)
                dk_sign_program "${program_kinds[$name]}" "$name" "$il" "$out_dir/$arch/user/$name"
                files+=("$out_dir/$arch/user/$name.sig")
                ;;
            *)
                rm -f "$out_dir/$arch/user/$name.sig"
                ;;
        esac
    done
    initrd_files+=("$out_dir/trusted-roots" "$out_dir/fonts/sans.ttf::fonts/sans.ttf" "$out_dir/fonts/mono.ttf::fonts/mono.ttf")
    if [ -f "$out_dir/$arch/user/dotos-build.pub" ]; then
        initrd_files+=("$out_dir/$arch/user/dotos-build.pub")
    fi

    # An app Process must refuse (#59): tampered-app's manifest widened after it was signed, to ask for every service.
    if [ -f "$out_dir/$arch/user/tampered-app.manifest" ]; then
        printf 'services = time, console, gui\n' >> "$out_dir/$arch/user/tampered-app.manifest"
    fi

    # Packages the Device subsystem must refuse (#51), from the test driver: a manifest changed after signing, and
    # manifests signed as they are that name another driver ABI or another architecture.
    if [ -f "$out_dir/$arch/user/test-driver.manifest" ]; then
        fixtures="$out_dir/$arch/user/fixtures"
        mkdir -p "$fixtures"
        driver_il="$(program_dir tests/UserPrograms/TestDriver)/bin/$configuration/net11.0/test-driver.dll"
        sed 's/^name = .*/name = fixture-tampered/' "$out_dir/$arch/user/test-driver.manifest" > "$fixtures/tampered.manifest"
        test_files+=("$out_dir/$arch/user/test-driver::drivers/fixture-tampered/driver.elf"
            "$out_dir/$arch/user/test-driver.sig::drivers/fixture-tampered/driver.elf.sig"
            "$fixtures/tampered.manifest::drivers/fixture-tampered/driver.manifest")
        other_arch=x64
        [ "$arch" = x64 ] && other_arch=arm64
        for fixture in abi arch; do
            cp "$out_dir/$arch/user/test-driver" "$fixtures/$fixture.elf"
            sed -e "s/^name = .*/name = fixture-$fixture/" \
                -e "$( [ $fixture = abi ] && echo 's/^abi = .*/abi = 9.0/' || echo "s/^arch = .*/arch = $other_arch/")" \
                "$out_dir/$arch/user/test-driver.manifest" > "$fixtures/$fixture.manifest"
            dotnet "$dk_sign" sign "$fixtures/$fixture.elf" "$driver_il" Driver "fixture-$fixture" --manifest "$fixtures/$fixture.manifest" \
                || dk_die "signing the fixture-$fixture package failed"
            test_files+=("$fixtures/$fixture.elf::drivers/fixture-$fixture/driver.elf"
                "$fixtures/$fixture.elf.sig::drivers/fixture-$fixture/driver.elf.sig"
                "$fixtures/$fixture.manifest::drivers/fixture-$fixture/driver.manifest")
        done
    fi
    dk_build_initrd "$out_dir/$arch/initrd.tar" "${initrd_files[@]}"
    dk_build_initrd "$out_dir/$arch/initrd-test.tar" "${initrd_files[@]}" "${test_files[@]}"
    dk_info "[$arch] compiling the debug build of kernel-tests"
    dk_debug_build=yes dk_compile_program "$ilc" "$arch" "$jit" "$kernel_tests/bin/Debug/net11.0/kernel-tests.dll" "$out_dir/$arch/debug/user/kernel-tests" "${user_objects[@]}"
    for i in "${!test_files[@]}"; do
        [ "${test_files[i]}" != "$out_dir/$arch/user/kernel-tests" ] || test_files[i]="$out_dir/$arch/debug/user/kernel-tests"
    done
    dk_build_initrd "$out_dir/$arch/initrd-debug.tar" "${initrd_files[@]}" "${test_files[@]}"

    if [ "$arch" = arm64 ]; then
        dk_info "[$arch] building the Raspberry Pi's kernel8.img"
        dk_build_pi_shim "$ilc" "$corlib_dll" "$configuration" "$out_dir/$arch"
        pi_dir=$(dk_pi_fetch) || exit 1
        # run.sh takes it from there, and never downloads.
        cp "$pi_dir/bcm2710-rpi-3-b.dtb" "$out_dir/$arch/"
    fi
done

if [ -z "$kernel_arches" ]; then
    dk_info "no kernel built; disk images left as they were"
    dk_info "done"
    exit 0
fi

# The packages of those apps, for every architecture that was built, and one that another key signed.
dk_info "making the test packages"
for version in 1.0.0 1.1.0; do
    programs=()
    for arch in $kernel_arches; do
        programs+=("$arch=$packages_dir/$version/$arch/package-app")
    done
    dotnet "$dk_sign" package "$packages_dir/package-app-$version.dkpkg" package-app "$version" "${programs[@]}" \
        "resources=$dk_repo_root/tests/UserPrograms/PackageApp/resources" || dk_die "packaging package-app $version failed"
done
for driver in virtio-console=0.2.0 virtio-console=0.0.9 virtio-console=0.3.0=changed acpi-battery=0.2.0 pci=9.0.0; do
    IFS='=' read -r name version how <<<"$driver"
    drivers=()
    for arch in $kernel_arches; do
        dk_driver_version "$arch" "$name" "$version" "$how"
        drivers+=("$arch=$packages_dir/$version$how/$arch/$name")
    done
    dotnet "$dk_sign" package "$packages_dir/$name-$version.dkpkg" "$name" "$version" "${drivers[@]}" || dk_die "packaging $name $version failed"
done
DK_SIGNING_KEY_DIR="$packages_dir/another-key" dotnet "$dk_sign" keygen > /dev/null || dk_die "no key for the package to refuse"
DK_SIGNING_KEY_DIR="$packages_dir/another-key" dotnet "$dk_sign" package "$packages_dir/another-key.dkpkg" package-app 2.0.0 "${programs[@]}" \
    || dk_die "packaging with another key failed"

dk_info "fetching Limine"
limine_dir=$(dk_limine_fetch)

dk_info "building the ESP and disk images"
# shellcheck disable=SC2086 # $kernel_arches holds fixed architecture names, split on purpose.
dk_build_esp "$out_dir/esp" "$limine_dir" initrd.tar $kernel_arches
# shellcheck disable=SC2086 # as above
dk_build_esp "$out_dir/esp-test" "$limine_dir" initrd-test.tar $kernel_arches
# The one for people has a menu, for the text console (#97). Tests that type into that have an image of their own.
dk_disk_size_mib=$dk_people_disk_size_mib dk_build_disk "$out_dir/esp" "" "$out_dir/disk.img" "$dk_menu_seconds" sealed
dk_disk_size_mib=$dk_people_disk_size_mib dk_build_disk "$out_dir/esp" "dk.console" "$out_dir/disk-console.img" 0 sealed
# The first again, for the tests that are at it as a person is and start a program of the tests there.
dk_disk_size_mib=$dk_people_disk_size_mib dk_build_disk "$out_dir/esp-test" "" "$out_dir/disk-with-tests.img" "$dk_menu_seconds" sealed
case " $kernel_arches " in
    *" arm64 "*) dk_build_pi_card "$pi_dir" "$out_dir/arm64" "$out_dir/disk.img" "$out_dir/pi-card.img" ;;
esac
# What the tests of Secure Boot change a byte of (#106). Limine says on the serial line what it refuses.
dk_build_disk "$out_dir/esp-test" "dk.test-exit" "$out_dir/disk-test-sealed.img" 0 sealed "serial: yes"
dk_build_disk "$out_dir/esp-test" "dk.test-exit" "$out_dir/disk-test.img"
# What the tests of a system update install (#166): its menu waits, and takes keys from the serial line.
dk_build_system_package "$out_dir/esp-test" 1.0.0 "dk.test-exit dk.test-scenario=shell" "$packages_dir/dotos-1.0.0.dkpkg" 10 "serial: yes"
dk_build_disk "$out_dir/esp-test" "dk.test-exit dk.test-scenario=shell" "$out_dir/disk-test-shell-sealed.img" 0 sealed
# Mostly waiting for the disk, one image at a time takes longer than everything before it: so several at once.
image_jobs=0
for scenario in $dk_test_scenarios; do
    if [ "$image_jobs" -eq 8 ]; then
        wait -n || dk_die "building a disk image failed"
        image_jobs=$((image_jobs - 1))
    fi
    dk_build_disk "$out_dir/esp-test" "dk.test-exit dk.test-scenario=$scenario" "$out_dir/disk-test-$scenario.img" &
    image_jobs=$((image_jobs + 1))
done
while [ "$image_jobs" -gt 0 ]; do
    wait -n || dk_die "building a disk image failed"
    image_jobs=$((image_jobs - 1))
done

for scenario in $dk_debug_scenarios; do
    # shellcheck disable=SC2086 # as above
    dk_debug_disk "$out_dir/disk-test-$scenario.img" "$out_dir/disk-test-$scenario-debug.img" $kernel_arches
done

# run.sh runs this tool with --no-build. Compiling it here, once, keeps concurrent runs (the boot
# tests start several) from compiling it together and colliding in the SDK's shared build cache.
dk_info "building build/tools/FindFirmware.cs"
dotnet build "$dk_repo_root/build/tools/FindFirmware.cs" -nologo -v q >&2 \
    || dk_die "building build/tools/FindFirmware.cs failed"

dk_info "done"
