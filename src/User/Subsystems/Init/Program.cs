using System;
using DotOS.Abi;
using DotOS.Hardware;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// Init (M6 #30, M8 #48, #49, M9 #56): the first user process. It starts the Name and Process subsystems from the
    /// initrd the kernel gave it and hands Process a copy; everything else starts through Process. It starts ApiNative,
    /// runs the sample app through it and waits for it, stops ApiNative, then starts Input, Time and Console (with
    /// <c>subsystem-tests</c>, runs their tests) and Device. In a normal boot, which gives it no argument, it then starts the
    /// shell on the console and supervises everything for good (#149). In a test boot it stops them, Process and Name, and
    /// ends; the kernel's boot ends with it. With the argument <c>crash</c> (the
    /// <c>init-crash</c> test, #31) it dereferences null on purpose instead, which must end Init and leave the kernel
    /// running; with <c>name-tests</c> it also runs the Name subsystem's tests.
    /// </summary>
    internal static class Program
    {
        // Name badges: each component Init starts gets its own, below Name's minted range, which owns the names it registers
        // (#48). A delegator may ask Name for new identities (#49).
        private const ulong NameTestsBadgeA = 2;
        private const ulong NameTestsBadgeB = 3;
        private const ulong NameTestsDelegator = 4 | NameBadges.Delegator;
        private const ulong ApiNativeNameBadge = 5 | NameBadges.Delegator;

        // Process badges (#56): each caller sees only the programs it started.
        private const ulong ApiNativeProcessBadge = 2;
        private const ulong SubsystemTestsProcessBadge = 3;

        // device-tests' capability to Device without a role (#51); 1 is Init's own there.
        private const ulong DeviceTestsPlainBadge = 2;
        private const ulong DeviceTestsOtherBadge = 3;

        // Device's own quota: room to read and hash each driver package while it indexes them. Each run of pages its heap
        // maps is a memory object, so a capability: indexing a few megabytes of packages fills the default 64.
        private const ulong DeviceMemoryBytes = 40UL * 1024 * 1024;
        private const ulong DeviceCapabilities = 384;

        // A watcher for each driver instance, of which it allows 32, and its own few (#70).
        private const ulong DeviceThreads = 48;

        // Storage's (#71): 2 MiB of cache for each of 16 disks and its copy of the initrd (#75), with room for the collector, and a thread for each.
        private const ulong StorageMemoryBytes = 76UL * 1024 * 1024;
        private const ulong StorageThreads = 24;
        private const ulong StorageCapabilities = 256;

        // A subsystem's (#78), as a driver's: a call runs in its caller's time, so this pays only for what it does by itself, such as finding disks
        // and writing back. Process has a fixed amount for everything, of which the default would take as much as four drivers or two apps.
        private const ulong ServiceCpuWeight = 16;

        // FileSystem's (#75): its threads for up to 16 volumes (VolumeFollower, MountedVolume), and a capability or two for each of 1024
        // sessions while they are given out.
        private const ulong FileSystemMemoryBytes = 20UL * 1024 * 1024;
        private const ulong FileSystemThreads = 80;
        private const ulong FileSystemCapabilities = 256;

        // Network's (#88): 16 cards with a megabyte of frames each at the most, and its packets and sockets.
        private const ulong NetworkMemoryBytes = 32UL * 1024 * 1024;
        private const ulong NetworkThreads = 16;
        private const ulong NetworkCapabilities = 384;
        private const ulong NetworkTestsCapabilities = 128;

        // Display's (#94), beside 4 bytes for each pixel of so many screens: what it puts together, the eight that apps may give it (#95), and what is on its way.
        private const ulong DisplayScreens = 11;
        private const ulong DisplayMemoryBytes = 64UL * 1024 * 1024;       // 32 of it for the lock's hash (LockHash), of which there can be two until the first is collected
        private const ulong DisplayThreads = 16;

        // The desktop's (#97), beside its background, which it has twice while it paints, and what the collector needs to move it.
        private const ulong DesktopScreens = 4;
        private const ulong DesktopMemoryBytes = 8UL * 1024 * 1024;
        private const ulong SoftwareMemoryBytes = 14UL * 1024 * 1024;
        private const ulong SettingsMemoryBytes = 12UL * 1024 * 1024;
        private const ulong FilesMemoryBytes = 16UL * 1024 * 1024;        // with the names of FileWork.MostEntries
        private const ulong PermissionThreads = 8;               // one for each question besides the two that serve
        private const ulong FirstTestBadge = 1UL << 32;          // two callers of Console without a role, as apps are
        private const int MaxAppManifestBytes = 4096;
        private const ulong DisplayCapabilities = 128;
        private const ulong FramebufferDescription = 3;                // HardwareRoot.CopyFirmware

        // Package's (#78): room for the largest program it hands out (PackageStore.MaxProgramBytes) and its own heap.
        private const ulong PackageMemoryBytes = 20UL * 1024 * 1024;
        private const ulong PackageCapabilities = 128;
        private const string BuildKeyMember = "dotos-build.pub";
        private const string DriversPrefix = "drivers/";
        private const int MaxKeyBytes = 4096;
        private const string RecordEnding = ".sig";
        private const string ManifestEnding = ".manifest";
        private const string RootsMember = "trusted-roots";             // the authorities whose certificates are believed (#93)
        private const int MaxRootsBytes = 1024 * 1024;
        private const string SansMember = "fonts/sans.ttf";              // what windows write with (#96)
        private const string MonoMember = "fonts/mono.ttf";
        private const int MaxFontBytes = 2 * 1024 * 1024;

        // A badge with no role (#56): a capability that may only read from a subsystem.
        internal const ulong NoRoleBadge = 1;

        // Volume-tests' own beside its role: Storage keeps one watcher for each badge, and FileSystem watches again after 5 quiet seconds (#171).
        private const ulong VolumeTestsBadge = 97;

        // Name keeps a capability for each registered name: room for its limit of 256 and the calls in flight.
        private const ulong NameCapabilities = 512;

        // Process carves every quota but Name's from its own (#56): ApiNative's, each app's, and the tests'.
        // Its memory is all that the machine has for programs, but for Init's own. To this comes what Init keeps of the initrd, and the copy of the drivers in it that Device
        // gets whenever it is started (#222).
        private const ulong InitMemoryBytes = 16UL * 1024 * 1024;
        private const ulong ProcessThreads = 900;       // of the root's 1024: Init has one for each program that it watches, and Name its own

        // Measured (#215): the most that each used in all integration tests, and about half as much again. These are ceilings and cost nothing (#257).
        private const ulong LogMemoryBytes = 10UL * 1024 * 1024;        // Config's too (#60)
        private const ulong LogCapabilities = 96;
        private const ulong PermissionMemoryBytes = 8UL * 1024 * 1024;
        private const ulong InputMemoryBytes = 6UL * 1024 * 1024;
        private const ulong TimeMemoryBytes = 5UL * 1024 * 1024;
        private const ulong PowerMemoryBytes = 5UL * 1024 * 1024;
        private const ulong ConsoleMemoryBytes = 8UL * 1024 * 1024;
        private const ulong ShellMemoryBytes = 8UL * 1024 * 1024;
        private const ulong DeployMemoryBytes = 10UL * 1024 * 1024;
        private const ulong PickerMemoryBytes = 12UL * 1024 * 1024;
        private const ulong TerminalMemoryBytes = 14UL * 1024 * 1024;
        private const ulong ProcessCapabilities = 7424;

        // What is set aside for each (#257), which nobody else can use: about what it has with the desktop up. For more, such as the lock's hash, there is what apps leave
        // free (IProcessService.Headroom). `memory` in the shell shows what each uses; MemoryTests fails when too little is left.
        private const ulong ConsoleGuaranteed = 5UL * 1024 * 1024;
        private const ulong ShellGuaranteed = 4UL * 1024 * 1024;
        private const ulong DeployGuaranteed = 2UL * 1024 * 1024;
        private const ulong PowerGuaranteed = 3UL * 1024 * 1024;
        private const ulong InputGuaranteed = 3UL * 1024 * 1024;
        private const ulong LogGuaranteed = 6UL * 1024 * 1024;
        private const ulong PermissionGuaranteed = 3UL * 1024 * 1024;
        private const ulong StorageGuaranteed = 34UL * 1024 * 1024;
        private const ulong TimeGuaranteed = 3UL * 1024 * 1024;
        private const ulong NetworkGuaranteed = 7UL * 1024 * 1024;
        private const ulong DisplayGuaranteed = 11UL * 1024 * 1024;
        private const ulong DesktopGuaranteed = 8UL * 1024 * 1024;
        private const ulong FileSystemGuaranteed = 6UL * 1024 * 1024;
        private const ulong PackageGuaranteed = 7UL * 1024 * 1024;
        private const ulong DeviceGuaranteed = 21UL * 1024 * 1024;
        private const ulong AcpiGuaranteed = 11UL * 1024 * 1024;
        private const ulong ApiNativeGuaranteed = 7UL * 1024 * 1024;
        private const ulong PickerGuaranteed = 3UL * 1024 * 1024;
        private const ulong NameGuaranteed = 2UL * 1024 * 1024;
        private const ulong ProcessGuaranteed = 32UL * 1024 * 1024;     // the initrd is in it
        private const ulong ProcessCpuWeight = 896;

        // ApiNative's own: apps' quotas come from Process now, so a waiting thread per app and a capability or two each.
        private const ulong ApiNativeMemoryBytes = 12UL * 1024 * 1024;
        private const ulong ApiNativeThreads = 64;
        private const ulong ApiNativeCapabilities = 256;
        private const ulong ApiNativeCpuWeight = 32;

        private const string SampleApp = "greeter-app";
        private const ulong AppEndedBit = 1;

        // The SDK's DriverFeeds bits (#58: IDeviceManager.Refeed).
        private const uint FeedsTime = 2;
        private const uint FeedsConsole = 4;

        // What Name and ApiNative get on their own endpoints: Receive to serve, and Send, Duplicate and Transfer to badge
        // capabilities to themselves.
        private const Rights ServerRights = Rights.Receive | Rights.Send | Rights.Duplicate | Rights.Transfer;

        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static Holder s_nothing = null;

        private static int Main(string[] args)
        {
            Debug.Print("hello from user mode");
            if (Arguments.Are("crash"))
            {
                Debug.Print("crashing on purpose");
                return s_nothing.Value;
            }

            var archive = ProgramArchive.Open(new MemoryObject(InitialHandles.Get(InitialHandles.FirstGrant)), out var opened);
            if (archive == null)
            {
                Debug.Print("the initrd could not be opened: " + Describe(opened));
                return 1;
            }

            var nameEndpoint = Endpoint.Create(out var created);
            var processEndpoint = Endpoint.Create(out var createdProcess);
            var apiEndpoint = Endpoint.Create(out var createdApi);
            var inputEndpoint = Endpoint.Create(out var createdInput);
            var timeEndpoint = Endpoint.Create(out var createdTime);
            var consoleEndpoint = Endpoint.Create(out var createdConsole);
            var deviceEndpoint = Endpoint.Create(out var createdDevice);
            var logEndpoint = Endpoint.Create(out var createdLog);
            var configEndpoint = Endpoint.Create(out var createdConfig);
            var acpiEndpoint = Endpoint.Create(out var createdAcpi);
            var storageEndpoint = Endpoint.Create(out var createdStorage);
            var filesEndpoint = Endpoint.Create(out var createdFiles);
            var packageEndpoint = Endpoint.Create(out var createdPackage);
            var powerEndpoint = Endpoint.Create(out var createdPower);
            var networkEndpoint = Endpoint.Create(out var createdNetwork);
            var displayEndpoint = Endpoint.Create(out var createdDisplay);
            var pickerEndpoint = Endpoint.Create(out var createdPicker);
            var permissionsEndpoint = Endpoint.Create(out var createdPermissions);
            var driverEndpoint = Endpoint.Create(out var createdDriver);       // where drivers ask ACPI (#67)
            if (created != Status.Ok || createdProcess != Status.Ok || createdApi != Status.Ok || createdInput != Status.Ok
                || createdTime != Status.Ok || createdConsole != Status.Ok || createdDevice != Status.Ok || createdLog != Status.Ok
                || createdConfig != Status.Ok || createdAcpi != Status.Ok || createdDriver != Status.Ok || createdPermissions != Status.Ok
                || createdStorage != Status.Ok || createdFiles != Status.Ok || createdPackage != Status.Ok || createdPower != Status.Ok
                || createdNetwork != Status.Ok || createdDisplay != Status.Ok || createdPicker != Status.Ok)
            {
                Debug.Print("no endpoints for the subsystems");
                return 1;
            }

            // Every subsystem is supervised (#58): restarted on the endpoint Init owns, so its clients keep their capabilities.
            var name = Run(archive, "name", NameOptions(nameEndpoint));
            if (name == null)
                return 1;
            var nameWatch = Supervised.WatchChild("name", name, watched =>
            {
                watched.Child = Run(archive, "name", NameOptions(nameEndpoint));
                return watched.Child != null;
            }, core: true);

            // The kernel names every test boot (#149); without a name, or in the shell's own test, the system stays up.
            var shellTests = Arguments.Are("shell-tests");
            // Without a name there is the desktop (#97), and with this one the text console as before it.
            var isConsole = Arguments.Are("console");
            var desktopTests = Arguments.Are("desktop-tests");
            var stays = args.Length == 0 || isConsole || shellTests || desktopTests;
            var ok = true;
            var process = StartProcess(ref archive, processEndpoint, out var processChild);
            if (process != null)
            {
                // Process is never restarted: the programs it started outlive it, and a new one could not take them back.
                var processWatch = Supervised.WatchChild("process", processChild, null, core: true);

                // Log and Config (#60) next, so every later subsystem gets its writer and section. Log reads the kernel's log
                // with a copy of the hardware root that has only the Read right, which cannot carve.
                var logRoot = new Capability(InitialHandles.Get(InitialHandles.FirstGrant + 1));
                var log = Supervise("log", process, StartLog(process, logEndpoint, logRoot, filesEndpoint),
                    () => StartLog(process, logEndpoint, logRoot, filesEndpoint), null);
                var config = Supervise("config", process, StartConfig(process, configEndpoint, filesEndpoint), () => StartConfig(process, configEndpoint, filesEndpoint), null);
                ok &= log != null && config != null;
                // Only once both run: minting calls them, and a call to one that never started would wait for ever.
                if (log != null && config != null)
                {
                    SystemLog.Use(logEndpoint, configEndpoint);
                    var auditor = SystemLog.Writer("process", LogBadges.Auditor);
                    var reader = logEndpoint.ForSharing(LogBadges.Reader, out _);
                    process.UseLog(auditor, reader);
                    CloseSent(auditor, reader);
                }
                // What the owner lets apps have (#213). Without it an app gets nothing that can be refused.
                NativeApiProxy appApi = null;
                var permissions = log == null || config == null ? null : Supervise("permissions", process, StartPermissions(process, permissionsEndpoint, configEndpoint, consoleEndpoint, timeEndpoint),
                    () => StartPermissions(process, permissionsEndpoint, configEndpoint, consoleEndpoint, timeEndpoint), () => GiveAppPermissions(appApi, permissionsEndpoint));
                ok &= permissions != null;
                var apiNative = StartApiNative(process, apiEndpoint, nameEndpoint, processEndpoint);
                var api = new NativeApiProxy(apiEndpoint.ForSending(INativeApi.InitBadge, out var madeApi));
                Supervised apiWatch = null;
                var hasPackages = false;
                var hasDisplay = false;
                var hasPicker = false;
                Terminals terminals = null;
                if (apiNative != null && madeApi == Status.Ok)
                {
                    GiveAppServices(api, timeEndpoint, consoleEndpoint);
                    GiveAppLogAndConfig(api);
                    GiveAppFiles(api, filesEndpoint);
                    GiveAppNetwork(api, networkEndpoint);
                    if (permissions != null)
                        GiveAppPermissions(api, permissionsEndpoint);
                    appApi = api;
                    apiWatch = Supervised.Watch("api-native", process, apiNative, watched =>
                    {
                        process.EndAllOf(ApiNativeProcessBadge, out _);         // its apps went with their supervisor
                        watched.Run = StartApiNative(process, apiEndpoint, nameEndpoint, processEndpoint);
                        if (watched.Run != null)
                        {
                            // The same endpoint, so the capability from the first start still reaches it.
                            GiveAppServices(api, timeEndpoint, consoleEndpoint);
                            GiveAppLogAndConfig(api);
                            GiveAppFiles(api, filesEndpoint);
                            GiveAppNetwork(api, networkEndpoint);
                            if (permissions != null)
                                GiveAppPermissions(api, permissionsEndpoint);
                            if (hasPackages)
                                GivePackages(api, packageEndpoint);
                            if (hasDisplay)
                                GiveDisplay(api, displayEndpoint, archive);
                            if (hasPicker)
                                GivePicker(api, pickerEndpoint);
                            terminals?.GiveAll();
                        }

                        return watched.Run != null;
                    });
                    ok &= RunApp(api, SampleApp);
                    if (Arguments.Are("name-tests"))
                        ok &= RunNameTests(process, nameEndpoint) & ApiNativeRefusesNonPrograms(api);
                }
                else
                {
                    ok = false;
                }

                // The platform's devices (#52, #65) at every boot but the devices scenario, whose test bus carves edu itself.
                var deviceTests = args.Length == 2 && args[0] == "device-tests";

                // ACPI (#62), where the machine has its tables: it reports the devices once it has loaded them, which the boot does
                // not wait for.
                var hasAcpi = TryCopyAcpiTables(out var acpiTables);
                var acpi = hasAcpi ? Supervise("acpi", process, StartAcpi(process, acpiEndpoint, driverEndpoint, acpiTables),
                    () => TryCopyAcpiTables(out var fresh) ? StartAcpi(process, acpiEndpoint, driverEndpoint, fresh) : null, () =>
                    {
                        if (!deviceTests)
                            GiveDevices(acpiEndpoint, deviceEndpoint);
                    }) : null;
                ok &= acpi != null || !hasAcpi;

                // Input, Time and Console (#56); Console follows Input as a subscriber. A restarted Time or Console has lost
                // what drivers gave it, so Device reloads those drivers (#58).
                var input = Supervise("input", process, StartInput(process, inputEndpoint),
                    () => StartInput(process, inputEndpoint), () => TellInput(inputEndpoint));
                var time = Supervise("time", process, StartTime(process, timeEndpoint, networkEndpoint),
                    () => StartTime(process, timeEndpoint, networkEndpoint), () => Refeed(deviceEndpoint, FeedsTime));
                // Only a system that stays up types on the kernel's serial port (#149).
                var serial = stays ? CarveSerial() : default;
                var console = Supervise("console", process,
                    StartConsole(process, consoleEndpoint, inputEndpoint, serial),
                    () => StartConsole(process, consoleEndpoint, inputEndpoint, serial),
                    () => Refeed(deviceEndpoint, FeedsConsole));
                ok &= input != null && time != null && console != null;
                if (ok && Arguments.Are("subsystem-tests"))
                    ok &= RunSubsystemTests(process, processEndpoint, inputEndpoint, timeEndpoint, consoleEndpoint) & RunAppPolicyTests(api);
                // Device (#51), with the driver packages; with device-tests, its tests.
                var device = Supervise("device", process, StartDevice(process, archive, deviceEndpoint, processEndpoint, filesEndpoint), () =>
                {
                    // Its drivers went with their supervisor, and hold hardware a new Device must carve again.
                    process.EndAllOf(IProcessService.DeviceBadge, out _);
                    return StartDevice(process, archive, deviceEndpoint, processEndpoint, filesEndpoint);
                }, () =>
                {
                    GiveServices(deviceEndpoint, inputEndpoint, timeEndpoint, consoleEndpoint);
                    if (!deviceTests)
                        StartPlatform(deviceEndpoint);
                    if (!deviceTests && acpi != null && !acpi.Failed)
                        GiveDevices(acpiEndpoint, deviceEndpoint);
                });
                ok &= device != null;
                if (ok)
                    GiveServices(deviceEndpoint, inputEndpoint, timeEndpoint, consoleEndpoint);
                if (ok && !deviceTests)
                    StartPlatform(deviceEndpoint);
                if (ok && !deviceTests && acpi != null)
                    GiveDevices(acpiEndpoint, deviceEndpoint);
                // Storage (#71) finds the disks by itself, whenever they come and whenever Device restarts.
                var storage = device == null ? null : Supervise("storage", process, StartStorage(process, storageEndpoint, deviceEndpoint),
                    () => StartStorage(process, storageEndpoint, deviceEndpoint), null);
                ok &= storage != null;
                // FileSystem (#75) follows the volumes as Storage follows the disks.
                var files = storage == null ? null : Supervise("filesystem", process, StartFileSystem(process, filesEndpoint, storageEndpoint, deviceEndpoint, timeEndpoint),
                    () => StartFileSystem(process, filesEndpoint, storageEndpoint, deviceEndpoint, timeEndpoint), null);
                ok &= files != null;
                // Package (#78), and from now on installed apps can be started.
                var packages = files == null ? null : Supervise("package", process, StartPackage(process, archive, packageEndpoint, filesEndpoint, consoleEndpoint, deviceEndpoint),
                    () => StartPackage(process, archive, packageEndpoint, filesEndpoint, consoleEndpoint, deviceEndpoint), null);
                ok &= packages != null;
                hasPackages = packages != null;
                if (hasPackages && apiWatch != null)
                    GivePackages(api, packageEndpoint);
                // Network (#88) follows the cards as Storage follows the disks. The drivers' own tests need the cards for themselves.
                var hasNetwork = device != null && !Arguments.Are("network-tests");
                var network = !hasNetwork ? null : Supervise("network", process, StartNetwork(process, networkEndpoint, deviceEndpoint),
                    () => StartNetwork(process, networkEndpoint, deviceEndpoint), null);
                ok &= !hasNetwork || network != null;
                // Display (#94) takes the framebuffer when Device has it. In a named test boot the test reads the input and has the framebuffer.
                var pixels = stays ? BootPixels() : 0;
                var display = pixels == 0 || device == null ? null : Supervise("display", process, StartDisplay(process, displayEndpoint, deviceEndpoint, inputEndpoint, consoleEndpoint, pixels),
                    () => StartDisplay(process, displayEndpoint, deviceEndpoint, inputEndpoint, consoleEndpoint, pixels), () =>
                    {
                        TellInput(inputEndpoint, true);
                        TellReturned(api, "display");
                    });
                if (display != null)
                {
                    display.Ended = () => TellInput(inputEndpoint, false);
                    TellInput(inputEndpoint, true);
                    hasDisplay = true;
                    if (apiWatch != null)
                        GiveDisplay(api, displayEndpoint, archive);
                }

                ok &= pixels == 0 || display != null;
                var ownApps = display == null || isConsole || shellTests || apiWatch == null ? null : AppsWithWindows(archive);
                var wanted = ownApps == null ? default : Notification.Create(out _);
                var programs = ownApps == null ? null : new OnDemand(process, wanted);
                programs?.Add(SystemPrograms.Software, () => StartSoftware(process, apiEndpoint, timeEndpoint, packageEndpoint, filesEndpoint));
                programs?.Add(SystemPrograms.Files, () => StartFiles(process, apiEndpoint, filesEndpoint));
                programs?.Add(SystemPrograms.Settings, () => StartSettings(process, apiEndpoint, packageEndpoint, configEndpoint, permissionsEndpoint));
                if (programs != null)
                {
                    terminals = new Terminals(process, api, (number, endpoint, ended) => StartTerminal(process, apiEndpoint, number, endpoint, ended),
                        (number, console) => StartShell(process, console, deviceEndpoint, timeEndpoint, filesEndpoint, packageEndpoint, apiEndpoint, INativeApi.TerminalShellBadge + number,
                            permissionsEndpoint, powerEndpoint, networkEndpoint, processEndpoint));
                    for (uint i = 0; i < SystemPrograms.MostTerminals; i++)
                    {
                        var number = i;
                        programs.Add(SystemPrograms.Terminal, () => terminals.Start(number));
                    }
                }

                programs?.Begin();
                Func<ServiceRunInfo> startPicker = () => StartPicker(process, apiEndpoint, pickerEndpoint, filesEndpoint);
                var picker = ownApps == null ? null : Supervise("picker", process, startPicker(), startPicker, () => TellReturned(api, "picker"));
                if (picker != null)
                {
                    hasPicker = true;
                    GivePicker(api, pickerEndpoint);
                }

                Func<ServiceRunInfo> startDesktop = () => StartDesktop(process, apiEndpoint, timeEndpoint, displayEndpoint, packageEndpoint, powerEndpoint, wanted, pixels, ownApps);
                var desktop = ownApps == null ? null : Supervise("desktop", process, startDesktop(), startDesktop, null);
                if (ok && deviceTests)
                    ok &= RunDeviceTests(process, deviceEndpoint, args[1]);
                if (ok && args.Length == 1 && args[0] == "bus-tests")
                    ok &= RunBusTests(process, deviceEndpoint);
                if (ok && args.Length == 1 && args[0] == "driver-tests")
                    ok &= RunDriverTests(process, deviceEndpoint, consoleEndpoint, inputEndpoint, timeEndpoint);
                if (ok && Arguments.Are("sharing-tests"))
                    ok &= RunSharingTests(process, deviceEndpoint);
                if (ok && Arguments.Are("storage-tests"))
                    ok &= RunSessionTests(process, deviceEndpoint, "storage", ServiceRoles.Storage);
                if (ok && Arguments.Are("network-tests"))
                    ok &= RunSessionTests(process, deviceEndpoint, "network", ServiceRoles.Network);
                if (ok && Arguments.Are("network-stack-tests"))
                    ok &= RunNetworkTests(process, network, networkEndpoint, deviceEndpoint, "stack", "stack-again");
                if (ok && Arguments.Are("network-app-tests"))
                    ok &= RunNetworkApp(api, new PermissionsProxy(permissionsEndpoint.ForSending(IPermissions.OwnerBadge, out _)), network, nameEndpoint, inputEndpoint, networkEndpoint);
                if (ok && Arguments.Are("network-speed-tests"))
                    ok &= RunNetworkTests(process, network, networkEndpoint, deviceEndpoint, "speed");
                if (ok && args.Length == 1 && args[0] == "volume-tests")
                    ok &= RunVolumeTests(process, storage, device, storageEndpoint, deviceEndpoint, "volumes", "volumes-there", "volumes-device", "volumes-again");
                if (ok && Arguments.Are("hot-plug-tests"))
                    ok &= RunVolumeTests(process, storage, device, storageEndpoint, deviceEndpoint, "hot-plug");
                if (ok && Arguments.Are("file-tests"))
                    ok &= RunFileTests(process, files, storage, device, filesEndpoint, deviceEndpoint, null, "files", "after-filesystem", "after-storage", "after-device");
                if (ok && Arguments.Are("fat-tests"))
                    ok &= RunFileTests(process, files, storage, device, filesEndpoint, deviceEndpoint, null, "fat");
                if (ok && Arguments.Are("file-hot-plug-tests"))
                    ok &= RunFileTests(process, files, storage, device, filesEndpoint, deviceEndpoint, null, "hot-plug");
                if (ok && Arguments.Are("system-tests"))
                    ok &= RunFileTests(process, files, storage, device, filesEndpoint, deviceEndpoint, api, "system 1", "system 2", "system 3", "system 4")
                        && SupervisionTests.Restarted(apiWatch, () => RunApp(api, "data-app"))        // a new ApiNative gives it the same directory (#74)
                        && LogConfigTests.IsSettingKept();
                if (ok && Arguments.Are("supervision-tests"))
                    ok &= SupervisionTests.Run(process, nameWatch, apiWatch, permissions, input, time, console, device, acpi, nameEndpoint, apiEndpoint, permissionsEndpoint, inputEndpoint,
                        timeEndpoint, consoleEndpoint, deviceEndpoint, acpiEndpoint, processEndpoint);
                if (ok && Arguments.Are("log-config-tests"))
                    ok &= LogConfigTests.Run(process, api, logEndpoint, inputEndpoint, consoleEndpoint);
                if (ok && Arguments.Are("debug-tests"))
                    ok &= DebugTests.Run(process, api, processEndpoint, consoleEndpoint, deviceEndpoint, apiEndpoint, inputEndpoint);
                if (ok && Arguments.Are("core-loss"))
                    SupervisionTests.LoseProcess(processWatch);
                if (shellTests)
                    WatchPointer(process, inputEndpoint);
                if (stays)
                    StayUp(process, shellTests ? new[] { new[] { console, acpi }, new[] { display }, new[] { input } } : desktopTests ? new[] { new[] { desktop }, new[] { display } } : null, () => StartShell(process, consoleEndpoint, deviceEndpoint, timeEndpoint, filesEndpoint, packageEndpoint, apiEndpoint, INativeApi.ShellBadge, permissionsEndpoint,
                        shellTests ? default : powerEndpoint, hasNetwork ? networkEndpoint : default, processEndpoint), () => StartDeploy(process, deviceEndpoint, packageEndpoint), new DebugLine(process, processEndpoint, consoleEndpoint, deviceEndpoint, apiEndpoint), powerEndpoint, deviceEndpoint, displayEndpoint, filesEndpoint,
                        acpi != null ? acpiEndpoint : default, shellTests);
                if (apiWatch != null)
                    Shutdown.CloseApps(apiEndpoint);
                // While its cards still work: it gives its addresses back.
                ok &= !hasNetwork || (network != null && network.Stop(networkEndpoint));
                desktop?.End();
                programs?.End();
                picker?.End();
                // Before Device takes the framebuffer back.
                ok &= display == null || display.Stop(displayEndpoint);
                // Each before what it writes to: the filesystems' drivers, then the disks'.
                ok &= packages != null && packages.Stop(packageEndpoint);
                // What is logged from here on is not on disk: FileSystem's last flush has to be the last change.
                SystemLog.Finish();
                ok &= files != null && files.Stop(filesEndpoint);
                ok &= storage != null && storage.Stop(storageEndpoint);
                ok &= device != null && device.Stop(deviceEndpoint);
                ok &= console != null && console.Stop(consoleEndpoint);
                ok &= time != null && time.Stop(timeEndpoint);
                ok &= input != null && input.Stop(inputEndpoint);
                if (acpi != null)
                    Shutdown.PrepareFirmware(acpiEndpoint);
                ok &= acpi == null || acpi.Stop(acpiEndpoint);
                ok &= apiWatch != null && apiWatch.Stop(apiEndpoint);
                ok &= permissions != null && permissions.Stop(permissionsEndpoint);
                ok &= config != null && config.Stop(configEndpoint);
                ok &= log != null && log.Stop(logEndpoint);
                ok &= processWatch.Stop(processEndpoint);
            }
            else
            {
                ok = false;
            }

            ok &= nameWatch.Stop(nameEndpoint);
            if (Shutdown.IsUnderWay)
                Shutdown.StopMachine();
            return ok ? 0 : 1;
        }

        // The kernel's serial port (#149), which only Console gets; none when the kernel refuses.
        private static SerialConsole CarveSerial()
        {
            var status = new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1)).CarveSerial(out var serial);
            if (status != Status.Ok)
                Debug.Print("the kernel gave no serial port: " + Describe(status));
            return serial;
        }

        // Console: its endpoint, Input as a subscriber, its Log writer, and in a system that stays up the kernel's serial port.
        private static ServiceRunInfo StartConsole(ProcessServiceProxy process, Endpoint consoleEndpoint, Endpoint inputEndpoint, SerialConsole serial)
        {
            var input = inputEndpoint.ForSending(ServiceRoles.Subscriber, out _);
            var writer = SystemLog.Writer("console", LogBadges.Auditor);
            if (!serial.IsValid)
                return StartService(process, "console", new ProgramOptions { MemoryBytes = ConsoleMemoryBytes, MemoryGuaranteed = ConsoleGuaranteed, CpuWeight = ServiceCpuWeight }, consoleEndpoint, input, writer);
            var own = consoleEndpoint.Duplicate(Rights.Receive | Rights.Transfer, out var status);
            var port = new Capability(serial.Handle).Duplicate(Rights.Read | Rights.Write | Rights.Transfer, out var copied);
            if (status != Status.Ok || copied != Status.Ok)
                return null;
            var id = Spawn(process, "console", new ProgramOptions { MemoryBytes = ConsoleMemoryBytes, MemoryGuaranteed = ConsoleGuaranteed, CpuWeight = ServiceCpuWeight },
                new[] { new Capability(own.Handle), new Capability(input.Handle), new Capability(writer.Handle), port },
                new[] { Rights.Receive, Rights.Send, Rights.Send, Rights.Read | Rights.Write }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("console", id, ended);
        }

        // The shell (#149): Console with its own badge, Device as an admin, and Time; and FileSystem to change all but /System and /Apps (#174), Package as an admin ApiNative to
        // start apps (#78), Power as an admin (#79), Network to see what there is (#88), Permissions for the owner's word (#213), and Process to see what programs use (#215).
        private static ServiceRunInfo StartShell(ProcessServiceProxy process, Endpoint consoleEndpoint, Endpoint deviceEndpoint, Endpoint timeEndpoint,
            Endpoint filesEndpoint, Endpoint packageEndpoint, Endpoint apiEndpoint, ulong apiBadge, Endpoint permissionsEndpoint, Endpoint powerEndpoint, Endpoint networkEndpoint, Endpoint processEndpoint)
        {
            var console = consoleEndpoint.ForSending(IConsole.ShellBadge, out var madeConsole);
            var device = deviceEndpoint.ForSending(ServiceRoles.Admin, out var madeDevice);
            var time = timeEndpoint.ForSending(NoRoleBadge, out var madeTime);
            var files = filesEndpoint.ForSending(ServiceRoles.FileEditor, out var madeFiles);
            var packages = packageEndpoint.ForSending(ServiceRoles.Admin, out var madePackages);
            var api = apiEndpoint.ForSending(apiBadge, out var madeApi);
            var permissions = permissionsEndpoint.ForSending(IPermissions.OwnerBadge, out var madePermissions);
            var processes = processEndpoint.ForSending(IProcessService.ViewerBadge, out var madeProcesses);
            var madePower = Status.Ok;
            var power = powerEndpoint.IsValid ? powerEndpoint.ForSending(ServiceRoles.Admin, out madePower) : default;
            var madeNetwork = Status.Ok;
            var network = networkEndpoint.IsValid ? networkEndpoint.ForSending(ServiceRoles.Subscriber, out madeNetwork) : default;
            if (madeConsole != Status.Ok || madeDevice != Status.Ok || madeTime != Status.Ok || madeFiles != Status.Ok || madePackages != Status.Ok || madeApi != Status.Ok
                || madePower != Status.Ok || madeNetwork != Status.Ok || madePermissions != Status.Ok || madeProcesses != Status.Ok)
            {
                Debug.Print("no capabilities for the shell");
                return null;
            }

            var id = Spawn(process, "shell", new ProgramOptions { MemoryBytes = ShellMemoryBytes, MemoryGuaranteed = ShellGuaranteed, CpuWeight = ServiceCpuWeight },
                new[]
                {
                    new Capability(console.Handle), new Capability(device.Handle), new Capability(time.Handle), new Capability(files.Handle), new Capability(packages.Handle),
                    new Capability(api.Handle), new Capability(power.Handle), new Capability(network.Handle), new Capability(permissions.Handle),
                    new Capability(processes.Handle),
                },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("shell", id, ended);
        }

        // Deploy (#78): Device without a role, for the line that dk deploy sends on, and Package, to which it can only pass on what comes.
        private static ServiceRunInfo StartDeploy(ProcessServiceProxy process, Endpoint deviceEndpoint, Endpoint packageEndpoint)
        {
            var device = deviceEndpoint.ForSending(NoRoleBadge, out var madeDevice);
            var packages = packageEndpoint.ForSending(IPackages.DeployBadge, out var madePackages);
            if (madeDevice != Status.Ok || madePackages != Status.Ok)
                return null;
            var id = Spawn(process, "deploy", new ProgramOptions { MemoryBytes = DeployMemoryBytes, MemoryGuaranteed = DeployGuaranteed, CpuWeight = ServiceCpuWeight },
                new[] { new Capability(device.Handle), new Capability(packages.Handle) }, new[] { Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("deploy", id, ended);
        }

        // Power (#79): its endpoint, Device without a role, for the power button and the temperatures, and `wanted` to signal how the machine is
        // to stop.
        private static ServiceRunInfo StartPower(ProcessServiceProxy process, Endpoint powerEndpoint, Endpoint deviceEndpoint, Notification wanted)
        {
            var own = powerEndpoint.Duplicate(Rights.Receive | Rights.Transfer, out var copied);
            var device = deviceEndpoint.ForSending(NoRoleBadge, out var madeDevice);
            var signaller = wanted.ForSignalling(out var made);
            var settings = SystemLog.Section("power", "config.profile = string balanced");
            if (copied != Status.Ok || madeDevice != Status.Ok || made != Status.Ok)
                return null;
            var id = Spawn(process, "power", new ProgramOptions { MemoryBytes = PowerMemoryBytes, MemoryGuaranteed = PowerGuaranteed, CpuWeight = ServiceCpuWeight },
                new[] { new Capability(own.Handle), new Capability(device.Handle), new Capability(signaller.Handle), new Capability(settings.Handle) },
                new[] { Rights.Receive, Rights.Send, Rights.Signal, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("power", id, ended);
        }

        // A normal boot's end state (#149): the shell runs, and the watchers restart whatever ends, until Power says that the machine is to stop (#79). A
        // subsystem that did not start leaves the rest running.
        private static void StayUp(ProcessServiceProxy process, Supervised[][] killedInTests, Func<ServiceRunInfo> startShell, Func<ServiceRunInfo> startDeploy,
            DebugLine debugLine, Endpoint powerEndpoint, Endpoint deviceEndpoint, Endpoint displayEndpoint, Endpoint filesEndpoint, Endpoint acpiEndpoint, bool isShellTest)
        {
            var wanted = Notification.Create(out var made);
            Func<ServiceRunInfo> startPower = () => StartPower(process, powerEndpoint, deviceEndpoint, wanted);
            // The shell's test presses the power button and gets the machine hot, and goes on.
            var power = isShellTest || made != Status.Ok ? null : Supervise("power", process, startPower(), startPower, null);
            var deploy = Supervise("deploy", process, startDeploy(), startDeploy, null);
            var shell = Supervise("shell", process, startShell(), startShell, null);
            if (shell != null)
                shell.MayExit = true;
            Debug.Print(shell != null ? "the system is up" : "the system is up, without a shell");

            // The shell's test ends the shell twice, using it in between; then Console goes too, and the shell must find it again;
            // and ACPI, whose events must go on (#66). The next time it is Display, whose picture must come back, and then Input (#94). In the desktop's test (#97) it is
            // the desktop, and then Display.
            for (var i = 0; killedInTests != null && shell != null && i < killedInTests.Length; i++)
            {
                while (shell.Restarts < i + 2)
                {
                    debugLine.Look();
                    Thread.Sleep(50);
                }

                foreach (var each in killedInTests[i])
                    each?.Kill();
            }

            ulong how;
            while (true)
            {
                debugLine.Look();
                var status = debugLine.Service == null ? wanted.Wait(DebugLine.LookNanoseconds, out how) : wanted.Wait(out how);
                if (status == Status.TimedOut)
                    continue;
                if (status != Status.Ok)
                {
                    Thread.Sleep(IdleMilliseconds);         // there is none to wait for
                    continue;
                }

                if ((how & (IPower.TurnOffBit | IPower.RestartBit)) != 0)
                    break;

                if ((how & IPower.ProfileBit) != 0)
                    UsePowerProfile(powerEndpoint);
                if ((how & IPower.SuspendBit) != 0)
                    Suspend(powerEndpoint, new Suspension(s_displayRuns ? displayEndpoint : default, filesEndpoint, deviceEndpoint, acpiEndpoint));
                if (CpuRequestBits.TryUnpack(how, out var cpu, out var request))
                    ChangeCpu(powerEndpoint, cpu, request);
            }

            Shutdown.Begin((how & IPower.RestartBit) != 0);
            shell?.End();
            deploy?.End();
            debugLine.End();
            power?.Stop(powerEndpoint);
        }

        // For Power (#109), as below.
        private static void Suspend(Endpoint powerEndpoint, Suspension suspension)
        {
            var result = suspension.Run();
            var status = Bounded.Call(powerEndpoint, IPower.InitBadge, own => new PowerProxy(own).SuspendDone(result, suspension.RefusedBy));
            if (status != Status.Ok)
                Debug.Print("power was not told about the suspension: " + Describe(status));
        }

        // For Power (#101), which holds no hardware.
        private static void ChangeCpu(Endpoint powerEndpoint, uint cpu, CpuRequest request)
        {
            var root = new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            bool isOnline;
            var result = request == CpuRequest.Look ? root.LookAtCpu(cpu, out isOnline) : root.ChangeCpu(cpu, request == CpuRequest.BringBack, out isOnline);
            if (request != CpuRequest.Look && result == Status.Ok)
                Debug.Print("cpu " + cpu.ToString() + (isOnline ? " is on again" : " is off"));
            var own = powerEndpoint.ForSending(IPower.InitBadge, out var status);
            if (status == Status.Ok)
                status = new PowerProxy(own).CpuDone(result, isOnline);
            CloseSent(own);
            if (status != Status.Ok)
                Debug.Print("power was not told about cpu " + cpu.ToString() + ": " + Describe(status));
        }

        // As above (#102).
        private static void UsePowerProfile(Endpoint powerEndpoint)
        {
            var profile = PowerProfile.Balanced;
            var own = powerEndpoint.ForSending(IPower.InitBadge, out var status);
            if (status == Status.Ok)
                status = new PowerProxy(own).GetProfile(out profile);
            CloseSent(own);
            if (status == Status.Ok)
                status = new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1)).UsePowerProfile(profile);
            Debug.Print(status == Status.Ok ? "the cpus go by the power profile " + PowerProfiles.NameOf(profile) : "the power profile stays as it was: " + Describe(status));
        }

        private const ulong IdleMilliseconds = 60_000;

        // Input's Config section (#60): its keymap, US by default.
        private static ServiceRunInfo StartInput(ProcessServiceProxy process, Endpoint inputEndpoint) =>
            StartService(process, "input", new ProgramOptions { MemoryBytes = InputMemoryBytes, MemoryGuaranteed = InputGuaranteed, CpuWeight = ServiceCpuWeight }, inputEndpoint, InputSection());

        private static Endpoint InputSection() => SystemLog.Section("input", "config.keymap = string us\nconfig.pointer-speed = int 100");

        // The kernel's copy of the ACPI tables (#62); false on a machine without them.
        private static bool TryCopyAcpiTables(out MemoryObject tables) =>
            new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1)).CopyFirmware(false, out tables) == Status.Ok;

        // ACPI (#62): its endpoint and the kernel's checked access to what firmware's code names (#63), then the tables, moved to
        // it. It holds no hardware.
        private static ServiceRunInfo StartAcpi(ProcessServiceProxy process, Endpoint acpiEndpoint, Endpoint driverEndpoint, MemoryObject tables)
        {
            var run = SpawnAcpi(process, acpiEndpoint, driverEndpoint);
            if (run == null)
            {
                tables.Close();
                return null;
            }

            var caller = acpiEndpoint.ForSending(IAcpi.InitBadge, out var status);
            if (status == Status.Ok)
                status = new AcpiProxy(caller).UseTables(tables);
            else
                tables.Close();
            CloseSent(caller);
            if (status != Status.Ok)
                Debug.Print("acpi has no tables: " + Describe(status));
            return run;
        }

        // A capability to Device for ACPI (#65), with which it can report devices and nothing else.
        private static void GiveDevices(Endpoint acpiEndpoint, Endpoint deviceEndpoint)
        {
            var devices = deviceEndpoint.ForSending(ServiceRoles.Firmware, out var status);
            var caller = status == Status.Ok ? acpiEndpoint.ForSending(IAcpi.InitBadge, out status) : default;
            if (status == Status.Ok)
                status = new AcpiProxy(caller).UseDevices(devices);
            CloseSent(caller, devices);
            if (status != Status.Ok)
                Debug.Print("acpi cannot report devices: " + Describe(status));
        }

        private static ServiceRunInfo SpawnAcpi(ProcessServiceProxy process, Endpoint acpiEndpoint, Endpoint driverEndpoint)
        {
            var own = acpiEndpoint.Duplicate(Rights.Receive | Rights.Transfer, out var status);
            if (status != Status.Ok)
                return null;
            status = new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1)).CarveRegions(out var regions);
            if (status != Status.Ok)
            {
                own.Close();
                Debug.Print("the kernel gave acpi no access to regions: " + Describe(status));
                return null;
            }

            // It makes a handle for each device's driver, which Device takes back with the device.
            const Rights lending = ServerRights | Rights.Revoke;
            var drivers = driverEndpoint.Duplicate(lending, out status);
            if (status != Status.Ok)
            {
                own.Close();
                regions.Close();
                return null;
            }

            var id = Spawn(process, "acpi", new ProgramOptions { MemoryGuaranteed = AcpiGuaranteed },
                new[] { new Capability(own.Handle), new Capability(regions.Handle), new Capability(drivers.Handle) },
                new[] { Rights.Receive, Rights.Read | Rights.Write, lending }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("acpi", id, ended);
        }

        // Log (#60): its endpoint to serve, a read-only copy of the hardware root for the kernel's log ring, and its directory (#78).
        // FileSystem comes later; until then Log's calls to it wait, on a thread of their own.
        private static ServiceRunInfo StartLog(ProcessServiceProxy process, Endpoint logEndpoint, Capability root, Endpoint filesEndpoint)
        {
            var own = logEndpoint.Duplicate(ServerRights, out var duplicated);
            // Transfer too, so Process can pass it on; Process grants Log only Read.
            var reader = root.Duplicate(Rights.Read | Rights.Transfer, out var copied);
            var files = filesEndpoint.ForSending(ServiceRoles.LogFiles, out var made);
            if (duplicated != Status.Ok || copied != Status.Ok || made != Status.Ok)
            {
                Debug.Print("no capabilities for log");
                return null;
            }

            var id = Spawn(process, "log", new ProgramOptions { MemoryBytes = LogMemoryBytes, MemoryGuaranteed = LogGuaranteed, Capabilities = LogCapabilities, CpuWeight = ServiceCpuWeight }, new[] { new Capability(own.Handle), reader, new Capability(files.Handle) },
                new[] { ServerRights, Rights.Read, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("log", id, ended);
        }

        // Config (#60) with its directory (#78), as Log.
        private static ServiceRunInfo StartConfig(ProcessServiceProxy process, Endpoint configEndpoint, Endpoint filesEndpoint)
        {
            var files = filesEndpoint.ForSending(ServiceRoles.ConfigFiles, out var status);
            return status == Status.Ok ? StartServer(process, "config", configEndpoint, files) : null;
        }

        // A subsystem that badges capabilities to itself (#60: Config) or hands its endpoint to the kernel (#61: Debug): its
        // endpoint with Receive, Send, Duplicate and Transfer, then each of `extras` (send only).
        internal static ServiceRunInfo StartServer(ProcessServiceProxy process, string program, Endpoint endpoint, params Endpoint[] extras)
        {
            var own = endpoint.Duplicate(ServerRights, out var status);
            if (status != Status.Ok)
                return null;
            var grants = new Capability[extras.Length + 1];
            var rights = new Rights[extras.Length + 1];
            grants[0] = new Capability(own.Handle);
            rights[0] = ServerRights;
            for (var i = 0; i < extras.Length; i++)
            {
                grants[i + 1] = new Capability(extras[i].Handle);
                rights[i + 1] = Rights.Send;
            }

            var id = Spawn(process, program, new ProgramOptions { MemoryBytes = LogMemoryBytes, MemoryGuaranteed = LogGuaranteed, CpuWeight = ServiceCpuWeight }, grants, rights, out var ended);
            return id == 0 ? null : new ServiceRunInfo(program, id, ended);
        }

        // #60: ApiNative's Log writer (it mints apps' writers, asks for crash reports, audits) and Config delegator.
        private static void GiveAppLogAndConfig(NativeApiProxy api)
        {
            var writer = SystemLog.Writer("api-native", LogBadges.AppDelegator | LogBadges.Reporter | LogBadges.Auditor);
            var delegator = SystemLog.ConfigDelegator(LogBadges.AppDelegator);
            var status = api.UseLogAndConfig(writer, delegator);
            CloseSent(writer, delegator);
            if (status != Status.Ok)
                Debug.Print("api-native has no Log or Config: " + Describe(status));
        }

        // #74, #227: ApiNative's capabilities to /Data, where each app has its own directory, and to /Shared.
        private static void GiveAppFiles(NativeApiProxy api, Endpoint files)
        {
            var data = files.ForSharing(ServiceRoles.AppData, out var status);
            var shared = files.ForSharing(ServiceRoles.SharedFiles, out var madeShared);
            if (status == Status.Ok)
                status = madeShared;
            if (status == Status.Ok)
                status = api.UseFiles(data, shared);
            CloseSent(data, shared);
            if (status != Status.Ok)
                Debug.Print("api-native has no files to give apps: " + Describe(status));
        }

        // #90: ApiNative's capability to have Network make sessions for apps, though that starts later.
        private static void GiveAppNetwork(NativeApiProxy api, Endpoint network)
        {
            var sessions = network.ForSharing(ServiceRoles.AppNetwork, out var status);
            if (status == Status.Ok)
                status = api.UseNetwork(sessions);
            CloseSent(sessions);
            if (status != Status.Ok)
                Debug.Print("api-native has no network to give apps: " + Describe(status));
        }

        // #213: ApiNative asks Permissions what an app may have. Nothing to do when Permissions was started again before there is an ApiNative.
        private static void GiveAppPermissions(NativeApiProxy api, Endpoint permissions)
        {
            if (api == null)
                return;
            var asking = permissions.ForSending(IPermissions.ApiNativeBadge, out var status);
            if (status == Status.Ok)
                status = api.UsePermissions(asking);
            CloseSent(asking);
            if (status != Status.Ok)
                Debug.Print("api-native cannot ask what apps may have: " + Describe(status));
        }

        // Permissions (#213): Config for what the owner decided and nothing else, Console to ask, Time to know how long ago something was used, and its Log writer for the audit.
        private static ServiceRunInfo StartPermissions(ProcessServiceProxy process, Endpoint permissionsEndpoint, Endpoint configEndpoint, Endpoint consoleEndpoint, Endpoint timeEndpoint)
        {
            var config = configEndpoint.ForSending(LogBadges.PermissionDelegator, out var madeConfig);
            var prompt = consoleEndpoint.ForSending(ServiceRoles.Prompt, out var madePrompt);
            var time = timeEndpoint.ForSending(NoRoleBadge, out var madeTime);
            return madeConfig != Status.Ok || madePrompt != Status.Ok || madeTime != Status.Ok ? null
                : StartService(process, "permissions", new ProgramOptions { MemoryBytes = PermissionMemoryBytes, MemoryGuaranteed = PermissionGuaranteed, Threads = PermissionThreads, CpuWeight = ServiceCpuWeight }, permissionsEndpoint, config, prompt, time, SystemLog.Writer("permissions", LogBadges.Auditor));
        }

        // What Init made only to send, once the call that sent it is over: the receiver has its own copy (#152).
        private static void CloseSent(params Endpoint[] sent)
        {
            foreach (var endpoint in sent)
            {
                if (endpoint.IsValid)
                    endpoint.Close();
            }
        }

        private static ProgramOptions NameOptions(Endpoint nameEndpoint)
        {
            var options = new ProgramOptions { Capabilities = NameCapabilities, MemoryGuaranteed = NameGuaranteed };
            options.Grant(nameEndpoint, ServerRights);
            return options;
        }

        // A service started through Process, supervised; null when it did not start.
        private static Supervised Supervise(string name, ProcessServiceProxy process, ServiceRunInfo first, Func<ServiceRunInfo> start, Action restarted)
        {
            if (first == null)
                return null;
            return Supervised.Watch(name, process, first, watched =>
            {
                watched.Run = start();
                return watched.Run != null;
            }, restarted);
        }

        // #59: ApiNative's capabilities to the services an app may declare, with Duplicate to pass copies on and Revoke to take them back (#213).
        private static void GiveAppServices(NativeApiProxy api, Endpoint time, Endpoint console)
        {
            var clock = time.ForLending(0, out var madeTime);
            var terminal = console.ForLending(0, out var madeConsole);
            var status = api.UseServices(clock, terminal);
            CloseSent(clock, terminal);
            if (madeTime != Status.Ok || madeConsole != Status.Ok)
                status = Status.InvalidHandle;
            if (status != Status.Ok)
                Debug.Print("api-native has no services to give apps: " + Describe(status));
        }

        // #59: an app holds only what its manifest declares and policy allows, and only as it was signed.
        private static bool RunAppPolicyTests(NativeApiProxy api)
        {
            if (api == null)
                return false;
            var ok = RunApp(api, "policy-app", out var code) && code == 0;
            ok &= Refuses(api, "greedy-app", Status.MissingRights) & Refuses(api, "tampered-app", Status.MissingRights);
            if (ok)
                Debug.Print("apps start with only what their signed manifest declares and policy allows");
            return ok;
        }

        // #58: Device reloads the drivers that feed a restarted subsystem.
        private static void Refeed(Endpoint deviceEndpoint, uint feeds)
        {
            var caller = deviceEndpoint.ForSending(IDeviceManager.InitBadge, out var made);
            var status = made == Status.Ok ? new DeviceManagerProxy(caller).Refeed(feeds) : made;
            CloseSent(caller);
            if (status != Status.Ok)
                Debug.Print("device could not reload the drivers that feed a restarted subsystem: " + Describe(status));
        }

        // Of the initrd, what Device gets.
        private static bool IsForDevice(string member) => member.StartsWith(DriversPrefix, StringComparison.Ordinal) || member == BuildKeyMember;

        // And what Init needs later on: no program but Name, which it starts without Process.
        private static bool IsForInit(string member) =>
            member.IndexOf('/') >= 0 || member.EndsWith(RecordEnding) || member.EndsWith(ManifestEnding) || member == "name" || member == RootsMember || member == BuildKeyMember;

        // Process, with its endpoint and a quota for everyone else's, then the programs: the initrd itself moves to it, and `archive` is what Init keeps of it
        // from then on (#257). Null when any step fails.
        private static ProcessServiceProxy StartProcess(ref ProgramArchive archive, Endpoint processEndpoint, out ChildProcess child)
        {
            child = null;
            ProgramArchive kept = null;
            var some = archive.CopyMembers(IsForInit, out var copied);
            if (copied == Status.Ok)
                kept = ProgramArchive.Open(some, out copied);
            if (kept == null)
            {
                Debug.Print("no memory for init's part of the initrd: " + Describe(copied));
                return null;
            }

            // Nothing that Process starts can take Init's own.
            var own = InitMemoryBytes + kept.Bytes + kept.BytesOf(IsForDevice);
            if (CurrentProcess.Quota(out var quota) != Status.Ok || quota.MemoryLimit <= own + ProcessGuaranteed)
            {
                Debug.Print("no memory for process and what it starts: " + quota.MemoryLimit / (1024 * 1024) + " MiB");
                return null;
            }

            var options = new ProgramOptions
            {
                MemoryBytes = quota.MemoryLimit - own,
                MemoryGuaranteed = ProcessGuaranteed,
                Threads = ProcessThreads,
                Capabilities = ProcessCapabilities,
                CpuWeight = ProcessCpuWeight,
            };
            options.Grant(processEndpoint, Rights.Receive);
            child = Run(archive, "process", options);
            if (child == null)
                return null;

            var process = new ProcessServiceProxy(processEndpoint.ForSending(IProcessService.InitBadge, out var made));
            var programs = archive.Detach();
            archive = kept;
            var status = made != Status.Ok ? made : process.UsePrograms(programs);
            if (status == Status.Ok)
                return process;
            Debug.Print("process has no programs: " + Describe(status));
            return null;
        }

        // A program started through Process, with `grants` and their rights; its id, or 0 when it could not start. Bit 1 of
        // `ended` is signalled when it ends. Process gets copies: the grants, made for this start, close here either way (#152).
        private static ulong Spawn(ProcessServiceProxy process, string program, ProgramOptions quota, Capability[] grants, Rights[] rights,
            out Notification ended)
        {
            ended = Notification.Create(out var status);
            ulong id = 0;
            if (status == Status.Ok)
            {
                status = process.Prepare(program, quota.Arguments, quota.MemoryBytes, quota.MemoryGuaranteed, quota.Threads, quota.Capabilities, quota.CpuWeight,
                    string.Empty, out var spawn);
                for (var i = 0; status == Status.Ok && i < grants.Length; i++)
                    status = process.Grant(spawn, grants[i], rights[i]);
                var signaller = status == Status.Ok ? ended.ForSignalling(out status) : default;
                if (status == Status.Ok)
                    status = process.Run(spawn, signaller, out id);
                else if (spawn != 0)
                    process.Kill(spawn);
                if (signaller.IsValid)
                    signaller.Close();
            }

            foreach (var grant in grants)
            {
                if (grant.IsValid)
                    grant.Close();
            }

            if (status == Status.Ok)
            {
                Debug.Print("started " + program);
                return id;
            }

            Debug.Print("could not start " + program + ": " + Describe(status));
            if (ended.IsValid)
                ended.Close();
            return 0;
        }

        // A subsystem through Process serving `endpoint` (a copy with Receive), with `extra` (Send) when given; null on failure.
        // A service through Process: its endpoint to receive on, then each extra capability (send only) that is valid.
        private static ServiceRunInfo StartService(ProcessServiceProxy process, string program, Endpoint endpoint, params Endpoint[] extras) =>
            StartService(process, program, new ProgramOptions { CpuWeight = ServiceCpuWeight }, endpoint, extras);

        private static ServiceRunInfo StartService(ProcessServiceProxy process, string program, ProgramOptions quota, Endpoint endpoint, params Endpoint[] extras)
        {
            var own = endpoint.Duplicate(Rights.Receive | Rights.Transfer, out var status);
            if (status != Status.Ok)
                return null;
            extras ??= new Endpoint[0];
            var count = 1;
            for (var i = 0; i < extras.Length; i++)
            {
                if (extras[i].IsValid)
                    count++;
            }

            var grants = new Capability[count];
            var rights = new Rights[count];
            grants[0] = new Capability(own.Handle);
            rights[0] = Rights.Receive;
            for (int i = 0, at = 1; i < extras.Length; i++)
            {
                if (!extras[i].IsValid)
                    continue;
                grants[at] = new Capability(extras[i].Handle);
                rights[at++] = Rights.Send;
            }

            var id = Spawn(process, program, quota, grants, rights, out var ended);
            return id == 0 ? null : new ServiceRunInfo(program, id, ended);
        }

        // Storage (#71): its endpoint, Device with the one role that opens disks, and its Config section; then a copy of the initrd (#76),
        // which FileSystem shows. The system does without that copy.
        private static ServiceRunInfo StartStorage(ProcessServiceProxy process, Endpoint storageEndpoint, Endpoint deviceEndpoint)
        {
            var disks = deviceEndpoint.ForSending(ServiceRoles.Storage, out var made);
            if (made != Status.Ok)
                return null;
            var run = StartService(process, "storage", new ProgramOptions { MemoryBytes = StorageMemoryBytes, MemoryGuaranteed = StorageGuaranteed, Threads = StorageThreads, Capabilities = StorageCapabilities, CpuWeight = ServiceCpuWeight },
                storageEndpoint, disks, SystemLog.Section("storage", "config.write-back-seconds = int 5"));
            if (run == null)
                return null;
            var caller = storageEndpoint.ForSending(IStorage.InitBadge, out made);
            MemoryObject copy = default;
            if (made == Status.Ok)
                made = process.CopyPrograms(out copy);
            if (made == Status.Ok)
                made = new StorageProxy(caller).UseInitrd(copy);
            CloseSent(caller);
            if (made != Status.Ok)
            {
                copy.Close();                               // a call that failed left it here
                Debug.Print("storage has no initrd: " + Describe(made));
            }

            return run;
        }

        // Network (#88): its endpoint, Device with the one role that opens network cards, and its Config section.
        // With Network to see and reach it, though that starts later: for time servers (#89).
        private static ServiceRunInfo StartTime(ProcessServiceProxy process, Endpoint timeEndpoint, Endpoint networkEndpoint)
        {
            var network = networkEndpoint.ForSending(ServiceRoles.Network | ServiceRoles.Subscriber, out var made);
            return made != Status.Ok ? null : StartService(process, "time", new ProgramOptions { MemoryBytes = TimeMemoryBytes, MemoryGuaranteed = TimeGuaranteed, CpuWeight = ServiceCpuWeight }, timeEndpoint, network, SystemLog.Section("time", "config.time-servers = string"));
        }

        private static ServiceRunInfo StartNetwork(ProcessServiceProxy process, Endpoint networkEndpoint, Endpoint deviceEndpoint)
        {
            var cards = deviceEndpoint.ForSending(ServiceRoles.Network, out var made);
            return made != Status.Ok ? null : StartService(process, "network",
                new ProgramOptions { MemoryBytes = NetworkMemoryBytes, MemoryGuaranteed = NetworkGuaranteed, Threads = NetworkThreads, Capabilities = NetworkCapabilities, CpuWeight = ServiceCpuWeight }, networkEndpoint, cards, SystemLog.Section("network", "config.address-secret = string"));
        }

        // How many pixels the boot framebuffer has, from the kernel's copy of its description (#55); 0 without one.
        private static ulong BootPixels()
        {
            if (new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1)).CopyFirmware(FramebufferDescription, out var copy) != Status.Ok)
                return 0;
            var bytes = copy.ReadAll(out _);
            copy.Close();
            if (bytes == null || bytes.Length < 32)
                return 0;
            var width = bytes[16] | (ulong)bytes[17] << 8;           // both fit in two bytes, or its driver refuses it
            var height = bytes[24] | (ulong)bytes[25] << 8;
            return width * height;
        }

        // Display (#94): its endpoint, and Device, Input and Console with the roles that are its own.
        private static ServiceRunInfo StartDisplay(ProcessServiceProxy process, Endpoint displayEndpoint, Endpoint deviceEndpoint, Endpoint inputEndpoint, Endpoint consoleEndpoint,
            ulong pixels)
        {
            var devices = deviceEndpoint.ForSending(ServiceRoles.Display, out var madeDevices);
            var input = inputEndpoint.ForSending(ServiceRoles.Subscriber | ServiceRoles.Display, out var madeInput);
            var console = consoleEndpoint.ForSending(ServiceRoles.Display, out var madeConsole);
            var settings = SystemLog.Section("display", "config.screen-lock = string\nconfig.lock-minutes = int 10");
            if (madeDevices != Status.Ok || madeInput != Status.Ok || madeConsole != Status.Ok)
                return null;
            var quota = new ProgramOptions
            {
                Arguments = pixels.ToString(), MemoryBytes = DisplayMemoryBytes + pixels * sizeof(uint) * DisplayScreens, MemoryGuaranteed = DisplayGuaranteed, Threads = DisplayThreads, Capabilities = DisplayCapabilities,
                CpuWeight = ServiceCpuWeight,
            };
            return StartService(process, "display", quota, displayEndpoint, devices, input, console, settings);
        }

        // The desktop (#97): ApiNative as the shell has it, but with windows; Time; Display and Package with its own role; Power. The two empty places are where an
        // app has its name and Console.
        private static ServiceRunInfo StartDesktop(ProcessServiceProxy process, Endpoint apiEndpoint, Endpoint timeEndpoint, Endpoint displayEndpoint, Endpoint packageEndpoint,
            Endpoint powerEndpoint, Notification wanted, ulong pixels, string apps)
        {
            var api = apiEndpoint.ForSending(INativeApi.DesktopBadge, out var madeApi);
            var time = timeEndpoint.ForSending(NoRoleBadge, out var madeTime);
            var display = displayEndpoint.ForSending(ServiceRoles.Desktop, out var madeDisplay);
            var packages = packageEndpoint.ForSending(ServiceRoles.Desktop, out var madePackages);
            var power = powerEndpoint.ForSending(ServiceRoles.Admin, out var madePower);
            var programs = wanted.ForSignalling(out var madePrograms);
            if (madePrograms != Status.Ok || madeApi != Status.Ok || madeTime != Status.Ok || madeDisplay != Status.Ok || madePackages != Status.Ok || madePower != Status.Ok)
                return null;
            var options = new ProgramOptions { Arguments = apps, MemoryBytes = DesktopMemoryBytes + pixels * sizeof(uint) * DesktopScreens, MemoryGuaranteed = DesktopGuaranteed, CpuWeight = ServiceCpuWeight };
            var id = Spawn(process, "desktop", options,
                new[]
                {
                    new Capability(api.Handle), default, new Capability(time.Handle), default, new Capability(display.Handle), new Capability(packages.Handle),
                    new Capability(power.Handle), new Capability(programs.Handle),
                },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Signal }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("desktop", id, ended);
        }

        // Software (#98), when the desktop asks for it (#99): ApiNative and Time as the desktop has them; Package as an administrator; and of the files only what fetch got.
        private static ServiceRunInfo StartSoftware(ProcessServiceProxy process, Endpoint apiEndpoint, Endpoint timeEndpoint, Endpoint packageEndpoint, Endpoint filesEndpoint)
        {
            var api = apiEndpoint.ForSending(INativeApi.SoftwareBadge, out var madeApi);
            var time = timeEndpoint.ForSending(NoRoleBadge, out var madeTime);
            var packages = packageEndpoint.ForSending(ServiceRoles.Admin, out var madePackages);
            var files = filesEndpoint.ForSending(ServiceRoles.FetchedFiles, out var madeFiles);
            if (madeApi != Status.Ok || madeTime != Status.Ok || madePackages != Status.Ok || madeFiles != Status.Ok)
                return null;
            var id = Spawn(process, "software", new ProgramOptions { MemoryBytes = SoftwareMemoryBytes, CpuWeight = ServiceCpuWeight },
                new[]
                {
                    new Capability(api.Handle), default, new Capability(time.Handle), default, new Capability(packages.Handle), new Capability(files.Handle),
                },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("software", id, ended);
        }

        // Files (#99), when the desktop asks for it: ApiNative for its windows and fonts, and the files as the shell has them.
        private static ServiceRunInfo StartFiles(ProcessServiceProxy process, Endpoint apiEndpoint, Endpoint filesEndpoint)
        {
            var api = apiEndpoint.ForSending(INativeApi.FilesBadge, out var madeApi);
            var files = filesEndpoint.ForSending(ServiceRoles.FileEditor, out var madeFiles);
            if (madeApi != Status.Ok || madeFiles != Status.Ok)
                return null;
            var id = Spawn(process, "files", new ProgramOptions { MemoryBytes = FilesMemoryBytes, CpuWeight = ServiceCpuWeight },
                new[] { new Capability(api.Handle), default, default, default, new Capability(files.Handle) },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("files", id, ended);
        }

        // Settings (#99), when the desktop asks for it: ApiNative for its windows and which apps there are; Package only to list them; Config for the owner's settings alone; and
        // Permissions as the shell has it.
        private static ServiceRunInfo StartSettings(ProcessServiceProxy process, Endpoint apiEndpoint, Endpoint packageEndpoint, Endpoint configEndpoint, Endpoint permissionsEndpoint)
        {
            var api = apiEndpoint.ForSending(INativeApi.SettingsBadge, out var madeApi);
            var packages = packageEndpoint.ForSending(ServiceRoles.Desktop, out var madePackages);
            var config = configEndpoint.ForSending(LogBadges.OwnerSettings, out var madeConfig);
            var permissions = permissionsEndpoint.ForSending(IPermissions.OwnerBadge, out var madePermissions);
            if (madeApi != Status.Ok || madePackages != Status.Ok || madeConfig != Status.Ok || madePermissions != Status.Ok)
                return null;
            var id = Spawn(process, "settings", new ProgramOptions { MemoryBytes = SettingsMemoryBytes, CpuWeight = ServiceCpuWeight },
                new[]
                {
                    new Capability(api.Handle), default, default, default, new Capability(packages.Handle), new Capability(config.Handle), new Capability(permissions.Handle),
                },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("settings", id, ended);
        }

        // Terminal (#99), when the desktop asks for it: ApiNative for its window and fonts; the endpoint where it is a console; and what says that its shell has ended.
        private static ServiceRunInfo StartTerminal(ProcessServiceProxy process, Endpoint apiEndpoint, uint number, Endpoint consoleEndpoint, Notification shellEnded)
        {
            var api = apiEndpoint.ForSending(INativeApi.TerminalBadge + number, out var madeApi);
            var own = consoleEndpoint.Duplicate(Rights.Receive | Rights.Transfer, out var madeOwn);
            var ended = new Capability(shellEnded.Handle).Duplicate(Rights.Wait | Rights.Transfer, out var madeEnded);
            if (madeApi != Status.Ok || madeOwn != Status.Ok || madeEnded != Status.Ok)
                return null;
            var id = Spawn(process, "terminal", new ProgramOptions { MemoryBytes = TerminalMemoryBytes, CpuWeight = ServiceCpuWeight },
                new[] { new Capability(api.Handle), default, default, default, new Capability(own.Handle), ended },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Receive, Rights.Wait }, out var over);
            return id == 0 ? null : new ServiceRunInfo("terminal", id, over);
        }

        // Picker (#186): ApiNative for its windows and fonts, where NativeApi looks for it; its endpoint; and the files without those of the system and of apps.
        private static ServiceRunInfo StartPicker(ProcessServiceProxy process, Endpoint apiEndpoint, Endpoint pickerEndpoint, Endpoint filesEndpoint)
        {
            var api = apiEndpoint.ForSending(INativeApi.PickerBadge, out var madeApi);
            var own = pickerEndpoint.Duplicate(Rights.Receive | Rights.Transfer, out var madeOwn);
            var files = filesEndpoint.ForSending(ServiceRoles.PickedFiles, out var madeFiles);
            if (madeApi != Status.Ok || madeOwn != Status.Ok || madeFiles != Status.Ok)
                return null;
            var id = Spawn(process, "picker", new ProgramOptions { MemoryBytes = PickerMemoryBytes, MemoryGuaranteed = PickerGuaranteed, CpuWeight = ServiceCpuWeight },
                new[] { new Capability(api.Handle), default, default, default, new Capability(own.Handle), new Capability(files.Handle) },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Receive, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("picker", id, ended);
        }

        private static void GivePicker(NativeApiProxy api, Endpoint pickerEndpoint)
        {
            var picker = pickerEndpoint.ForSending(IPicker.ApiNativeBadge, out var status);
            if (status == Status.Ok)
                status = api.UsePicker(picker);
            CloseSent(picker);
            if (status != Status.Ok)
                Debug.Print("apps cannot ask for files: " + Describe(status));
        }

        // Those of the initrd whose manifests ask for windows, with spaces between them, as many as an argument has room for.
        private static string AppsWithWindows(ProgramArchive archive)
        {
            const string suffix = ".manifest";
            const string services = "services";
            var apps = string.Empty;
            foreach (var member in archive.Names(string.Empty))
            {
                if (!member.EndsWith(suffix) || member.IndexOf('/') >= 0)
                    continue;
                var bytes = archive.Read(member, MaxAppManifestBytes) ?? Array.Empty<byte>();
                var chars = new char[bytes.Length];
                for (var i = 0; i < bytes.Length; i++)
                    chars[i] = (char)bytes[i];
                foreach (var line in new string(chars).Split('\n'))
                {
                    var name = member.Substring(0, member.Length - suffix.Length);
                    if (line.StartsWith(services) && line.IndexOf("gui") >= 0 && apps.Length + 1 + name.Length <= ProgramOptions.MaxArgumentsLength)
                        apps += (apps.Length == 0 ? string.Empty : " ") + name;
                }
            }

            return apps;
        }

        // #218: whoever has windows waits for what happens, and would not see that one of these was started again.
        private static void TellReturned(NativeApiProxy api, string name)
        {
            var status = api.ServiceReturned();
            if (status != Status.Ok)
                Debug.Print("apps were not told that " + name + " is back: " + Describe(status));
        }

        // Display (#95) for ApiNative, which may have it make the sessions of apps.
        private static void GiveDisplay(NativeApiProxy api, Endpoint displayEndpoint, ProgramArchive archive)
        {
            var display = displayEndpoint.ForSending(ServiceRoles.AppDisplay, out var status);
            if (status == Status.Ok)
                status = api.UseDisplay(display);
            CloseSent(display);
            if (status != Status.Ok)
                Debug.Print("api-native has no windows to give apps: " + Describe(status));
            status = GiveFont(api, FontKind.Sans, archive.Read(SansMember, MaxFontBytes));
            if (status == Status.Ok)
                status = GiveFont(api, FontKind.Mono, archive.Read(MonoMember, MaxFontBytes));
            if (status != Status.Ok)
                Debug.Print("api-native has no fonts to give apps: " + Describe(status));
        }

        private static Status GiveFont(NativeApiProxy api, FontKind kind, byte[] file)
        {
            var memory = InMemory(file, out var status);
            return memory == null ? status : api.UseFont(kind, memory.Detach(), (uint)file.Length);
        }

        // Memory with these bytes, to be sent; NotFound for none.
        private static PageBuffer InMemory(byte[] bytes, out Status status)
        {
            status = Status.NotFound;
            if (bytes == null)
                return null;
            var memory = PageBuffer.Allocate((bytes.Length + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out status);
            if (memory != null)
                status = memory.Write(0, bytes);
            if (memory == null || status == Status.Ok)
                return memory;
            memory.Close();
            return null;
        }

        // Whether Display runs, for Input, which gives events to nobody else then (#94); again when Input was started again.
        private static void TellInput(Endpoint inputEndpoint, bool isRunning)
        {
            s_displayRuns = isRunning;
            TellInput(inputEndpoint);
        }

        private static void TellInput(Endpoint inputEndpoint)
        {
            var admin = inputEndpoint.ForSending(ServiceRoles.Admin, out var status);
            if (status == Status.Ok)
                status = new InputProxy(admin).SetDisplay(s_displayRuns);
            CloseSent(admin);
            if (status != Status.Ok)
                Debug.Print("input does not know of display: " + Describe(status));
        }

        private static volatile bool s_displayRuns;

        // FileSystem (#75): its endpoint, to make sessions with too, Storage and Device with the roles that are its own, and Time.
        private static ServiceRunInfo StartFileSystem(ProcessServiceProxy process, Endpoint filesEndpoint, Endpoint storageEndpoint, Endpoint deviceEndpoint, Endpoint timeEndpoint)
        {
            var own = filesEndpoint.Duplicate(ServerRights, out var duplicated);
            var volumes = storageEndpoint.ForSending(ServiceRoles.Storage, out var madeVolumes);
            var drivers = deviceEndpoint.ForSending(ServiceRoles.FileSystem, out var madeDrivers);
            var time = timeEndpoint.ForSending(NoRoleBadge, out var madeTime);
            if (duplicated != Status.Ok || madeVolumes != Status.Ok || madeDrivers != Status.Ok || madeTime != Status.Ok)
            {
                Debug.Print("no capabilities for filesystem");
                return null;
            }

            var quota = new ProgramOptions
            {
                Arguments = BootVolume.Id,                  // which one belongs at / (#77)
                MemoryBytes = FileSystemMemoryBytes, MemoryGuaranteed = FileSystemGuaranteed,
                Threads = FileSystemThreads,
                Capabilities = FileSystemCapabilities,
                CpuWeight = ServiceCpuWeight,
            };
            var id = Spawn(process, "filesystem", quota,
                new[] { new Capability(own.Handle), new Capability(volumes.Handle), new Capability(drivers.Handle), new Capability(time.Handle) },
                new[] { ServerRights, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("filesystem", id, ended);
        }

        // Package (#78): its endpoint, FileSystem as /Apps and as /Data, and its Log writer; then the key whose packages it takes, and the
        // owner's prompt, which it asks at before a developer may deploy one. Where the machine starts from the system volume also /EFI, for new systems (#166).
        private static ServiceRunInfo StartPackage(ProcessServiceProxy process, ProgramArchive archive, Endpoint packageEndpoint, Endpoint filesEndpoint,
            Endpoint consoleEndpoint, Endpoint deviceEndpoint)
        {
            var pem = archive.Read(BuildKeyMember, MaxKeyBytes);
            var apps = filesEndpoint.ForSending(ServiceRoles.AppFiles, out var madeApps);
            var data = filesEndpoint.ForSending(ServiceRoles.AppData, out var madeData);
            var drivers = filesEndpoint.ForSending(ServiceRoles.DriverFiles, out var madeDrivers);
            var device = deviceEndpoint.ForSending(ServiceRoles.DriverInstaller, out var madeDevice);
            var madeBoot = Status.Ok;
            var boot = BootVolume.HasLoader && BootVolume.Id.Length != 0 ? filesEndpoint.ForSending(ServiceRoles.Firmware, out madeBoot) : default;
            if (pem == null || madeBoot != Status.Ok || madeApps != Status.Ok || madeData != Status.Ok || madeDrivers != Status.Ok || madeDevice != Status.Ok)
            {
                Debug.Print("no key or capabilities for package");
                return null;
            }

            var quota = new ProgramOptions { MemoryBytes = PackageMemoryBytes, MemoryGuaranteed = PackageGuaranteed, Capabilities = PackageCapabilities, CpuWeight = ServiceCpuWeight };
            var run = StartService(process, "package", quota, packageEndpoint, apps, data, SystemLog.Writer("package", LogBadges.Auditor), drivers, device, boot);
            if (run == null)
                return null;
            var text = new char[pem.Length];
            for (var i = 0; i < pem.Length; i++)
                text[i] = (char)pem[i];
            var caller = packageEndpoint.ForSending(IPackages.InitBadge, out var status);
            if (status == Status.Ok)
                status = new PackagesProxy(caller).UseKey(new string(text));
            CloseSent(caller);
            if (status != Status.Ok)
                Debug.Print("package has no key, so nothing can be installed: " + Describe(status));
            caller = packageEndpoint.ForSending(IPackages.InitBadge, out status);
            if (status == Status.Ok)
                status = new PackagesProxy(caller).UsePrompt(consoleEndpoint.ForSharing(ServiceRoles.Prompt, out _));
            CloseSent(caller);
            if (status != Status.Ok)
                Debug.Print("package cannot ask the owner, so nothing can be deployed: " + Describe(status));
            status = GiveRoots(archive, packageEndpoint);
            if (status != Status.Ok)
                Debug.Print("package has no authorities, so no server's certificate is believed: " + Describe(status));
            status = GiveNames(archive, packageEndpoint);
            if (status != Status.Ok)
                Debug.Print("package does not know the names of the system's programs: " + Describe(status));
            return run;
        }

        // Which programs the image has (#228): those with a signature record beside them, but for the drivers, whose names are apart.
        private static Status GiveNames(ProgramArchive archive, Endpoint packageEndpoint)
        {
            var text = new System.Text.StringBuilder();
            foreach (var member in archive.Names(string.Empty))
            {
                if (member.EndsWith(RecordEnding) && member.IndexOf('/') < 0)
                    text.Append(member.Substring(0, member.Length - RecordEnding.Length)).Append('\n');
            }

            var bytes = new byte[text.Length];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)text[i];
            return GiveList(bytes, packageEndpoint, (packages, list, length) => packages.ReserveNames(list, length));
        }

        private static Status GiveRoots(ProgramArchive archive, Endpoint packageEndpoint)
        {
            return GiveList(archive.Read(RootsMember, MaxRootsBytes), packageEndpoint, (packages, list, length) => packages.UseRoots(list, length));
        }

        private static Status GiveList(byte[] content, Endpoint packageEndpoint, Func<PackagesProxy, MemoryObject, uint, Status> give)
        {
            var memory = InMemory(content, out var status);
            if (memory == null)
                return status;
            var caller = packageEndpoint.ForSending(IPackages.InitBadge, out var made);
            if (status == Status.Ok && made == Status.Ok)
                status = give(new PackagesProxy(caller), memory.Detach(), (uint)content.Length);
            else
                memory.Close();
            CloseSent(caller);
            return made == Status.Ok ? status : made;
        }

        // ApiNative's capability to Package (#78), with which it gets the programs of installed apps and nothing else.
        private static void GivePackages(NativeApiProxy api, Endpoint packageEndpoint)
        {
            var packages = packageEndpoint.ForSending(IPackages.ApiNativeBadge, out var status);
            if (status == Status.Ok)
                status = api.UsePackages(packages);
            CloseSent(packages);
            if (status != Status.Ok)
                Debug.Print("api-native cannot start installed apps: " + Describe(status));
        }

        // How many Devices were started: each is told, so that it numbers its nodes as no other did (#161).
        private static ulong s_devices;

        // Device through Process, with its endpoint and a Process capability, then the driver packages of the initrd and the key they are checked with, moved to it. Null when any
        // step fails.
        private static ServiceRunInfo StartDevice(ProcessServiceProxy process, ProgramArchive archive, Endpoint deviceEndpoint, Endpoint processEndpoint, Endpoint filesEndpoint)
        {
            var own = deviceEndpoint.Duplicate(ServerRights, out var duplicated);
            var starter = processEndpoint.ForSending(IProcessService.DeviceBadge, out var made);
            // The drivers on the disk (#80), which it can only read.
            var drivers = filesEndpoint.ForSending(ServiceRoles.DriverFiles | ServiceRoles.FileReader, out var madeDrivers);
            if (duplicated != Status.Ok || made != Status.Ok || madeDrivers != Status.Ok)
            {
                Debug.Print("no capabilities for device");
                return null;
            }

            var root = new Capability(InitialHandles.Get(InitialHandles.FirstGrant + 1)).Duplicate(Rights.Manage | Rights.Duplicate | Rights.Transfer, out var rooted);
            if (rooted != Status.Ok)
            {
                Debug.Print("no hardware root for device");
                return null;
            }

            // Its Log writer (it mints drivers' writers, asks for crash reports, audits) and Config delegator (#60).
            var writer = SystemLog.Writer("device", LogBadges.DriverDelegator | LogBadges.Reporter | LogBadges.Auditor);
            var sections = SystemLog.ConfigDelegator(LogBadges.DriverDelegator);
            var id = Spawn(process, "device", new ProgramOptions { Arguments = s_devices++.ToString(), MemoryBytes = DeviceMemoryBytes, MemoryGuaranteed = DeviceGuaranteed, Threads = DeviceThreads, Capabilities = DeviceCapabilities },
                new[] { new Capability(own.Handle), new Capability(starter.Handle), root, new Capability(writer.Handle), new Capability(sections.Handle), new Capability(drivers.Handle) },
                new[] { ServerRights, Rights.Send, Rights.Manage | Rights.Duplicate, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            if (id == 0)
                return null;
            var run = new ServiceRunInfo("device", id, ended);
            var caller = deviceEndpoint.ForSending(IDeviceManager.InitBadge, out made);
            var packages = archive.CopyMembers(IsForDevice, out var copied);
            var status = made != Status.Ok ? made : copied != Status.Ok ? copied : new DeviceManagerProxy(caller).UsePackages(packages);
            CloseSent(caller);
            if (status != Status.Ok)
                Debug.Print("device has no packages: " + Describe(status));
            return run;
        }

        // Device's capabilities to the subsystems drivers feed (#55): Input and Time as a source, Console as admin.
        private static void GiveServices(Endpoint deviceEndpoint, Endpoint input, Endpoint time, Endpoint console)
        {
            var caller = deviceEndpoint.ForSending(IDeviceManager.InitBadge, out var made);
            var status = made;
            if (status == Status.Ok)
            {
                var keys = input.ForSharing(ServiceRoles.Source, out var madeInput);
                var clock = time.ForSharing(ServiceRoles.Source, out var madeTime);
                var terminal = console.ForSharing(ServiceRoles.Admin, out var madeConsole);
                status = new DeviceManagerProxy(caller).UseServices(keys, clock, terminal);
                CloseSent(caller, keys, clock, terminal);
                if (madeInput != Status.Ok || madeTime != Status.Ok || madeConsole != Status.Ok)
                    status = Status.InvalidHandle;
            }

            if (status != Status.Ok)
                Debug.Print("device has no subsystems to give drivers: " + Describe(status));
        }

        // Device makes the platform's root node, which starts the platform driver and, through it, the buses (#52).
        private static void StartPlatform(Endpoint deviceEndpoint)
        {
            var caller = deviceEndpoint.ForSending(IDeviceManager.InitBadge, out var made);
            var status = made != Status.Ok ? made : new DeviceManagerProxy(caller).StartPlatform();
            CloseSent(caller);
            if (status != Status.Ok)
                Debug.Print("device could not start the platform: " + Describe(status));
        }

        // The bus tests (#52): device-tests as a client only, with Device as an admin, finds edu through the platform's buses.
        private static bool RunBusTests(ProcessServiceProxy process, Endpoint device)
        {
            var admin = device.ForSending(ServiceRoles.Admin, out var made);
            if (made != Status.Ok)
                return false;
            var id = Spawn(process, "device-tests", new ProgramOptions { Arguments = "bus" }, new[] { new Capability(admin.Handle) },
                new[] { Rights.Send }, out var ended);
            return id != 0 && Ended(process, "device-tests", id, ended);
        }

        // Two devices on one driver instance, then two client processes on one device (#150); the second hears of the first's end.
        private static bool RunSharingTests(ProcessServiceProxy process, Endpoint device)
        {
            var admin = device.ForSending(ServiceRoles.Admin, out var madeAdmin);
            var one = device.ForSending(DeviceTestsPlainBadge, out var madeOne);
            var other = device.ForSending(DeviceTestsOtherBadge, out var madeOther);
            var firstEnded = Notification.Create(out var created);
            if (madeAdmin != Status.Ok || madeOne != Status.Ok || madeOther != Status.Ok || created != Status.Ok)
                return false;
            var told = new Capability(firstEnded.Handle).Duplicate(Rights.Wait | Rights.Transfer, out var copied);
            var id = Spawn(process, "device-tests", new ProgramOptions { Arguments = "sharing" }, new[] { new Capability(admin.Handle) },
                new[] { Rights.Send }, out var ended);
            if (copied != Status.Ok || id == 0 || !Ended(process, "device-tests", id, ended))
                return false;

            var first = Spawn(process, "device-tests", new ProgramOptions { Arguments = "first" }, new[] { new Capability(one.Handle) },
                new[] { Rights.Send }, out var endedFirst);
            var second = Spawn(process, "device-tests", new ProgramOptions { Arguments = "second" }, new[] { new Capability(other.Handle), told },
                new[] { Rights.Send, Rights.Wait }, out var endedSecond);
            var ok = first != 0 && Ended(process, "device-tests", first, endedFirst);
            firstEnded.Signal(AppEndedBit);
            return second != 0 && Ended(process, "device-tests", second, endedSecond) && ok;
        }

        // The tests of the drivers of disks (#70) and network cards (#87): Device as an admin, with the role that opens them, and without one.
        private static bool RunSessionTests(ProcessServiceProxy process, Endpoint device, string part, ulong role)
        {
            var admin = device.ForSending(ServiceRoles.Admin, out var madeAdmin);
            var opener = device.ForSending(role, out var madeOpener);
            var plain = device.ForSending(DeviceTestsPlainBadge, out var madePlain);
            if (madeAdmin != Status.Ok || madeOpener != Status.Ok || madePlain != Status.Ok)
                return false;
            var id = Spawn(process, "device-tests", new ProgramOptions { Arguments = part },
                new[] { new Capability(admin.Handle), new Capability(opener.Handle), new Capability(plain.Handle) },
                new[] { Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id != 0 && Ended(process, "device-tests", id, ended);
        }

        // The Network subsystem's tests (#88), with Network as a program that may reach the network, and without a role, and Device as an admin to end
        // drivers. After "stack" Network ends as in a crash. "speed" is a measurement, on one card.
        private static bool RunNetworkTests(ProcessServiceProxy process, Supervised network, Endpoint networkEndpoint, Endpoint deviceEndpoint, params string[] parts)
        {
            foreach (var part in parts)
            {
                var user = networkEndpoint.ForSending(ServiceRoles.Network, out var madeUser);
                var plain = networkEndpoint.ForSending(NoRoleBadge, out var madePlain);
                var admin = deviceEndpoint.ForSending(ServiceRoles.Admin, out var madeAdmin);
                if (madeUser != Status.Ok || madePlain != Status.Ok || madeAdmin != Status.Ok)
                    return false;
                var id = Spawn(process, "network-tests", new ProgramOptions { Arguments = part, Capabilities = NetworkTestsCapabilities },
                    new[] { new Capability(user.Handle), new Capability(plain.Handle), new Capability(admin.Handle) }, new[] { Rights.Send, Rights.Send, Rights.Send }, out var ended);
                if (id == 0 || !Ended(process, "network-tests", id, ended) || (part == "stack" && network.Kill() != Status.Ok))
                    return false;
            }

            return true;
        }

        // #90, #91: an app with sockets, and the owner, who answers its questions with yes. Network ends as in a crash, and later the app is blocked, once the app
        // has said with a name that it is ready for that.
        private static bool RunNetworkApp(NativeApiProxy api, PermissionsProxy permissions, Supervised network, Endpoint nameEndpoint, Endpoint inputEndpoint, Endpoint networkEndpoint)
        {
            var names = new NameServiceProxy(nameEndpoint.ForSending(NoRoleBadge, out var madeNames));
            var ended = Notification.Create(out var created);
            if (api == null || madeNames != Status.Ok || created != Status.Ok)
                return false;
            var status = api.StartApp("network-app", string.Empty, ended, out var id);
            if (status != Status.Ok)
            {
                Debug.Print("api-native could not start network-app: " + Describe(status));
                return false;
            }

            var owner = new InputProxy(inputEndpoint.ForSending(ServiceRoles.Source, out _));
            var isOver = false;
            while (!isOver && names.Lookup("test.network-app-ready", out _) != Status.Ok)
            {
                // Without a question these reach nobody.
                DebugTests.Type(owner, KeyCode.Y);
                DebugTests.Type(owner, KeyCode.Enter);
                isOver = ended.Wait(500_000_000, out _) == Status.Ok;
            }

            var ok = !isOver && api.DeclaredBy("network-app", out var declared, out var listening) == Status.Ok && listening == "machine, local; TCP 7000"
                && declared == (AppPermissions.NetworkMachine | AppPermissions.NetworkLocal | AppPermissions.Listen)
                && permissions.StateOf("network-app", AppPermissions.Listen, listening, out var state) == Status.Ok && state == PermissionState.Allowed
                && permissions.StateOf("network-app", AppPermissions.NetworkLocal, string.Empty, out state) == Status.Ok && state == PermissionState.Allowed && network.Kill() == Status.Ok;
            while (!isOver && names.Lookup("test.network-app-again", out _) != Status.Ok)
                isOver = ended.Wait(50_000_000, out _) == Status.Ok;
            ok &= !isOver && Decide(permissions, PermissionState.Refused);
            if (!isOver)
                ended.Wait(out _);
            ok &= api.AppExitStatus(id, out var code) == Status.Ok && code == 0;
            return ok && LeavesNothing(api, permissions, new NetworkProxy(networkEndpoint.ForSending(ServiceRoles.Network, out _)), owner);
        }

        // As net block and net unblock do it.
        private static bool Decide(PermissionsProxy permissions, PermissionState state)
        {
            var ok = true;
            foreach (var each in new[] { AppPermissions.NetworkMachine, AppPermissions.NetworkLocal, AppPermissions.Listen })
                ok &= permissions.Decide("network-app", each, string.Empty, state) == Status.Ok;
            return ok;
        }

        // An app that ends without closing its port leaves it to others (#184).
        private static bool LeavesNothing(NativeApiProxy api, PermissionsProxy permissions, NetworkProxy network, InputProxy owner)
        {
            const ushort port = 7000;
            var ended = Notification.Create(out _);
            if (!Decide(permissions, PermissionState.NotDecided) || api.StartApp("network-app", "leave", ended, out var id) != Status.Ok)
                return false;
            while (ended.Wait(500_000_000, out _) != Status.Ok)
            {
                DebugTests.Type(owner, KeyCode.Y);
                DebugTests.Type(owner, KeyCode.Enter);
            }

            var ok = api.AppExitStatus(id, out var code) == Status.Ok && code == 0;
            var arrived = Notification.Create(out _);
            var status = Status.AlreadyExists;
            for (var tries = 0; ok && status == Status.AlreadyExists && tries < 200; tries++)
            {
                Thread.Sleep(100);
                status = network.ListenTcp(0, 0, port, arrived.ForSignalling(out _), out _, out _);
            }

            Debug.Print(status == Status.Ok ? "the port of an app that ended is free" : "the port of an app that ended is not free: " + Describe(status));
            return status == Status.Ok;
        }

        // The Storage subsystem's tests (#71), with Storage as a filesystem would have it, as an admin and without a role, and Device as an
        // admin to end drivers. Then Storage ends as in a crash, and the tests go on with the one that follows; what they leave unflushed
        // at the very end is Storage's to write when it stops. Also the tests with disks that come and go (#72).
        private static bool RunVolumeTests(ProcessServiceProxy process, Supervised storage, Supervised device, Endpoint storageEndpoint, Endpoint deviceEndpoint, params string[] parts)
        {
            var killedAt = 0UL;
            foreach (var part in parts)
            {
                var opener = storageEndpoint.ForSending(ServiceRoles.Storage | VolumeTestsBadge, out var madeOpener);
                var lister = storageEndpoint.ForSending(ServiceRoles.Admin, out var madeLister);
                var plain = storageEndpoint.ForSending(NoRoleBadge, out var madePlain);
                var admin = deviceEndpoint.ForSending(ServiceRoles.Admin, out var madeAdmin);
                if (madeOpener != Status.Ok || madeLister != Status.Ok || madePlain != Status.Ok || madeAdmin != Status.Ok)
                    return false;
                var id = Spawn(process, "volume-tests", new ProgramOptions { Arguments = part == "volumes-device" ? part + " " + killedAt.ToString() : part },
                    new[] { new Capability(opener.Handle), new Capability(lister.Handle), new Capability(plain.Handle), new Capability(admin.Handle) },
                    new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
                if (id == 0 || !Ended(process, "volume-tests", id, ended))
                    return false;
                killedAt = Clock.MonotonicNanoseconds;
                if (part == "volumes" && storage.Kill() != Status.Ok)
                    return false;
                if (part == "volumes-there" && device.Kill() != Status.Ok)
                    return false;
            }

            return true;
        }

        // FileSystem's tests (#75), with FileSystem as an admin and without a role, and Device as an admin to end drivers. After the first part
        // FileSystem ends as in a crash, after the second Storage, and after the third Device; what the last leaves unflushed is written when they stop.
        // Also those of the filesystems themselves (#76) and of the system volume (#77).
        private static bool RunFileTests(ProcessServiceProxy process, Supervised files, Supervised storage, Supervised device, Endpoint filesEndpoint, Endpoint deviceEndpoint,
            NativeApiProxy api, params string[] parts)
        {
            var killedAt = 0UL;
            for (var i = 0; i < parts.Length; i++)
            {
                // With when something was last killed, to tell what came back after that.
                var part = parts[i] + " " + killedAt.ToString();
                var top = filesEndpoint.ForSending(ServiceRoles.Admin, out var madeTop);
                var plain = filesEndpoint.ForSending(NoRoleBadge, out var madePlain);
                var admin = deviceEndpoint.ForSending(ServiceRoles.Admin, out var madeAdmin);
                if (madeTop != Status.Ok || madePlain != Status.Ok || madeAdmin != Status.Ok)
                    return false;
                var id = Spawn(process, "file-tests", new ProgramOptions { Arguments = part },
                    new[] { new Capability(top.Handle), new Capability(plain.Handle), new Capability(admin.Handle) },
                    new[] { Rights.Send, Rights.Send, Rights.Send }, out var ended);
                if (id == 0 || !Ended(process, "file-tests", id, ended))
                    return false;
                // An app with a directory of its own (#74).
                if (api != null && !RunApp(api, "data-app"))
                    return false;
                killedAt = Clock.MonotonicNanoseconds;
                if (i + 1 < parts.Length && (i == 0 ? files : i == 1 ? storage : device).Kill() != Status.Ok)
                    return false;
            }

            return true;
        }

        // The device drivers' tests (#55): Device as admin, Console, Input as a subscriber, and Time.
        private static bool RunDriverTests(ProcessServiceProxy process, Endpoint device, Endpoint console, Endpoint input, Endpoint time)
        {
            var admin = device.ForSending(ServiceRoles.Admin, out var madeAdmin);
            var reader = console.ForSending(0, out var madeConsole);
            var subscriber = input.ForSending(ServiceRoles.Subscriber, out var madeInput);
            var clock = time.ForSending(0, out var madeTime);
            var display = device.ForSending(ServiceRoles.Display, out var madeDisplay);
            if (madeDisplay != Status.Ok || madeAdmin != Status.Ok || madeConsole != Status.Ok || madeInput != Status.Ok || madeTime != Status.Ok)
                return false;
            var id = Spawn(process, "device-tests", new ProgramOptions { Arguments = "drivers" },
                new[] { new Capability(admin.Handle), new Capability(reader.Handle), new Capability(subscriber.Handle), new Capability(clock.Handle), new Capability(display.Handle) },
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id != 0 && Ended(process, "device-tests", id, ended);
        }

        // Beside the shell in its test (#83): what the pointer does goes to the log, as nothing else shows it.
        private static void WatchPointer(ProcessServiceProxy process, Endpoint input)
        {
            // With Display's role, as nobody else gets events; and without it, to see that (#94).
            var subscriber = input.ForSending(ServiceRoles.Subscriber | ServiceRoles.Display | NoRoleBadge, out var made);
            var other = input.ForSending(ServiceRoles.Subscriber | NoRoleBadge, out var madeOther);
            if (made == Status.Ok && madeOther == Status.Ok)
                Spawn(process, "device-tests", new ProgramOptions { Arguments = "pointer" }, new[] { new Capability(subscriber.Handle), new Capability(other.Handle) },
                    new[] { Rights.Send, Rights.Send }, out _);
        }

        // The Device tests (#51), with Device as a source and admin, Device without a role, and the hardware root, which
        // the test bus carves edu's resources from; `ecam` is where it finds edu.
        private static bool RunDeviceTests(ProcessServiceProxy process, Endpoint device, string ecam)
        {
            var root = new Capability(InitialHandles.Get(InitialHandles.FirstGrant + 1)).Duplicate(Rights.Manage | Rights.Duplicate | Rights.Transfer, out var rooted);
            var grants = new[]
            {
                new Capability(device.ForSending(ServiceRoles.Source | ServiceRoles.Admin, out var made).Handle),
                new Capability(device.ForSending(DeviceTestsPlainBadge, out var madePlain).Handle),
                root,
            };
            if (made != Status.Ok || madePlain != Status.Ok || rooted != Status.Ok)
            {
                Debug.Print("no capabilities for device-tests");
                return false;
            }

            var id = Spawn(process, "device-tests", new ProgramOptions { Arguments = ecam }, grants,
                new[] { Rights.Send, Rights.Send, Rights.Manage | Rights.Duplicate }, out var ended);
            return id != 0 && Ended(process, "device-tests", id, ended);
        }

        // The subsystem tests (#56), with Process, Input (every role), Time as a source and without a role, and Console
        // as admin.
        private static bool RunSubsystemTests(ProcessServiceProxy process, Endpoint processEndpoint, Endpoint input, Endpoint time, Endpoint console)
        {
            var grants = new[]
            {
                new Capability(processEndpoint.ForSending(SubsystemTestsProcessBadge, out var made).Handle),
                new Capability(input.ForSending(ServiceRoles.Source | ServiceRoles.Subscriber | ServiceRoles.Admin, out var madeInput).Handle),
                new Capability(time.ForSending(ServiceRoles.Source, out var madeTime).Handle),
                new Capability(time.ForSending(NoRoleBadge, out var madePlain).Handle),
                new Capability(console.ForSending(ServiceRoles.Admin, out var madeConsole).Handle),
                new Capability(console.ForSending(FirstTestBadge, out var madeFirst).Handle),
                new Capability(console.ForSending(FirstTestBadge + 1, out var madeSecond).Handle),
            };
            if (madeFirst != Status.Ok || madeSecond != Status.Ok || made != Status.Ok || madeInput != Status.Ok || madeTime != Status.Ok || madePlain != Status.Ok || madeConsole != Status.Ok)
            {
                Debug.Print("no capabilities for subsystem-tests");
                return false;
            }

            var id = Spawn(process, "subsystem-tests", new ProgramOptions(), grants,
                new[] { Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id != 0 && Ended(process, "subsystem-tests", id, ended);
        }

        /// <summary>A program of the system that faults (#206), with a report as a supervised one's.</summary>
        internal static bool CrashesAndIsReported(ProcessServiceProxy process)
        {
            const string Crashing = "subsystem-tests";
            var id = Spawn(process, Crashing, new ProgramOptions { Arguments = "crash" }, new Capability[0], new Rights[0], out var ended);
            if (id == 0 || Supervised.WaitForEnd(process, new ServiceRunInfo(Crashing, id, ended), out var fault) != ChildProcess.KilledExitCode)
                return false;
            SystemLog.CrashReport(Crashing, fault);
            return true;
        }

        // Waits for a program started through Process to end and says how; true when it exited with 0.
        private static bool Ended(ProcessServiceProxy process, string program, ulong id, Notification ended)
        {
            ulong bits;
            Status status;
            do
            {
                status = ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & AppEndedBit) == 0);
            ended.Close();
            if (status == Status.Ok)
            {
                status = process.ExitStatus(id, out var code);
                if (status == Status.Ok)
                    status = Report(program, code);
            }
            if (status == Status.Ok)
                return true;
            if (status != Status.InvalidArgument)
                Debug.Print("could not wait for " + program + ": " + Describe(status));
            return false;
        }

        // "<program> exited with status <code>", or that it was killed; Ok only for 0.
        internal static Status Report(string program, ulong code)
        {
            if (code == ChildProcess.KilledExitCode)
            {
                Debug.Print(program + " was killed");
                return Status.InvalidArgument;
            }

            Debug.Print(program + " exited with status " + code);
            return code == 0 ? Status.Ok : Status.InvalidArgument;
        }

        // ApiNative through Process, with its own endpoint, a delegator's Name capability and a Process capability of its own.
        // Null when any step fails.
        private static ServiceRunInfo StartApiNative(ProcessServiceProxy process, Endpoint apiEndpoint, Endpoint nameEndpoint, Endpoint processEndpoint)
        {
            var own = apiEndpoint.Duplicate(ServerRights, out var duplicated);
            var delegator = nameEndpoint.ForSending(ApiNativeNameBadge, out var made);
            var starter = processEndpoint.ForSending(ApiNativeProcessBadge, out var madeStarter);
            if (duplicated != Status.Ok || made != Status.Ok || madeStarter != Status.Ok)
            {
                Debug.Print("no capabilities for api-native");
                return null;
            }

            var quota = new ProgramOptions
            {
                MemoryBytes = ApiNativeMemoryBytes, MemoryGuaranteed = ApiNativeGuaranteed,
                Threads = ApiNativeThreads,
                Capabilities = ApiNativeCapabilities,
                CpuWeight = ApiNativeCpuWeight,
            };
            var id = Spawn(process, "api-native", quota,
                new[] { new Capability(own.Handle), new Capability(delegator.Handle), new Capability(starter.Handle) },
                new[] { ServerRights, Rights.Send, Rights.Send }, out var ended);
            return id == 0 ? null : new ServiceRunInfo("api-native", id, ended);
        }

        // An app through ApiNative: started, waited for, and its status reported; true when it exited with 0.
        private static bool RunApp(NativeApiProxy api, string app) => RunApp(api, app, out var code) && code == 0;

        // Starts an app through ApiNative and waits for its end; false when it could not be started or its status read.
        internal static bool RunApp(NativeApiProxy api, string app, out ulong code)
        {
            code = 0;
            var ended = Notification.Create(out var created);
            if (created != Status.Ok)
                return false;
            var status = api.StartApp(app, string.Empty, ended, out var id);
            if (status != Status.Ok)
            {
                Debug.Print("api-native could not start " + app + ": " + Describe(status));
                ended.Close();
                return false;
            }

            Debug.Print("started " + app + " through api-native");
            ulong bits;
            do
            {
                status = ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & AppEndedBit) == 0);
            ended.Close();
            status = api.AppExitStatus(id, out code);
            if (status != Status.Ok)
            {
                Debug.Print("no exit status for " + app + ": " + Describe(status));
                return false;
            }

            Debug.Print(app + (code == ChildProcess.KilledExitCode ? " was killed" : " exited with status " + code));
            return true;
        }

        // A test (#49): ApiNative starts only native programs, so a member that is not one, and a name the initrd does not
        // hold, are refused.
        private static bool ApiNativeRefusesNonPrograms(NativeApiProxy api)
        {
            var ok = true;
            // Not a signed app, so Process refuses it before the loader would (#59).
            ok &= Refuses(api, "init.sig", Status.MissingRights);
            ok &= Refuses(api, "no-such-app", Status.NotFound);
            if (ok)
                Debug.Print("api-native refused a member that is not a program and one that is missing");
            return ok;
        }

        private static bool Refuses(NativeApiProxy api, string member, Status expected)
        {
            var ended = Notification.Create(out var created);
            var status = created != Status.Ok ? created : api.StartApp(member, string.Empty, ended, out _);
            ended.Close();
            if (status == expected)
                return true;
            Debug.Print("api-native gave " + Describe(status) + " for " + member);
            return false;
        }

        private static bool RunNameTests(ProcessServiceProxy process, Endpoint nameEndpoint)
        {
            var a = nameEndpoint.ForSending(NameTestsBadgeA, out var madeA);
            var b = nameEndpoint.ForSending(NameTestsBadgeB, out var madeB);
            var delegator = nameEndpoint.ForSending(NameTestsDelegator, out var madeDelegator);
            if (madeA != Status.Ok || madeB != Status.Ok || madeDelegator != Status.Ok)
            {
                Debug.Print("no Name capabilities for name-tests");
                return false;
            }

            var id = Spawn(process, "name-tests", new ProgramOptions(),
                new[] { new Capability(a.Handle), new Capability(b.Handle), new Capability(delegator.Handle) },
                new[] { Rights.Send, Rights.Send, Rights.Send }, out var ended);
            return id != 0 && Ended(process, "name-tests", id, ended);
        }

        // Starts a program, saying so; null when it could not be started.
        private static ChildProcess Run(ProgramArchive archive, string program, ProgramOptions options)
        {
            var status = archive.Start(program, options, out var child, out var reason);
            if (status != Status.Ok)
            {
                Debug.Print("could not start " + program + ": " + reason + " (" + Describe(status) + ")");
                return null;
            }

            Debug.Print("started " + program);
            return child;
        }

        // Waits for a child to end and says how; true when it exited with 0.
        private static bool Ended(ChildProcess child)
        {
            var status = child.Wait(out var code);
            if (status != Status.Ok)
            {
                Debug.Print("could not wait for " + child.Name + ": " + Describe(status));
                return false;
            }

            if (code == ChildProcess.KilledExitCode)
            {
                Debug.Print(child.Name + " was killed");
                return false;
            }

            Debug.Print(child.Name + " exited with status " + code);
            return code == 0;
        }

        private static string Describe(Status status) => ((ulong)status).ToString();

        private sealed class Holder
        {
            public int Value = 1;
        }
    }
}
