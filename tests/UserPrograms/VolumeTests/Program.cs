using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.VolumeTests
{
    /// <summary>
    /// The Storage subsystem in the guest (#71). Initial handles: 3 Storage as a filesystem has it, 4 Storage as an admin, 5 Storage
    /// without a role, 6 Device as an admin. "volumes" checks everything and ends with every change flushed; Init then kills Storage, and
    /// "volumes-again" finds it all there and leaves changes for the interval and for Storage's end. The host checks the files. "hot-plug"
    /// is <see cref="HotPlug"/>.
    /// </summary>
    internal static class Program
    {
        private const ulong WaitNanoseconds = 60_000_000_000;
        private const ulong IntervalNanoseconds = 5_000_000_000;
        private const int ManyRequests = 1500;

        // Where in each volume things are written, in blocks; the host knows them too.
        private const ulong FlushedAt = 16;
        private const uint FlushedBlocks = 20;
        private const ulong TimedAt = 48;
        private const ulong LeftAt = 56;
        private const uint FewBlocks = 3;

        // What the host put on its disks, by the partitions' own ids; and the disk without a table, by its size.
        private static readonly Expected[] s_expected =
        {
            new Expected("10000000-0000-0000-0000-000000000001", "0FC63DAF-8483-4772-8E79-3D69D8477DE4", "first", 64, 3000, 512, false),
            new Expected("10000000-0000-0000-0000-000000000002", "EBD0A0A2-B9E5-4433-87C0-68B6B72699C7", "second", 3064, 2000, 512, false),
            new Expected("20000000-0000-0000-0000-000000000001", "0FC63DAF-8483-4772-8E79-3D69D8477DE4", "large blocks", 8, 500, 4096, false),
            new Expected("30000000-0000-0000-0000-000000000001", "0FC63DAF-8483-4772-8E79-3D69D8477DE4", "damaged", 64, 3000, 512, true),
            new Expected("40000000-0000-0000-0000-000000000001", "0FC63DAF-8483-4772-8E79-3D69D8477DE4", "protected", 64, 3000, 512, true),
            new Expected("5EED0071-01", "83", string.Empty, 64, 1000, 512, false),
            new Expected("5EED0071-05", "83", string.Empty, 1192, 1000, 512, false),
            new Expected("5EED0071-06", "0C", string.Empty, 2320, 800, 512, false),
            new Expected(string.Empty, string.Empty, string.Empty, 0, 5000, 512, false),
        };

        private static StorageProxy s_storage;
        private static StorageProxy s_lister;
        private static DeviceManagerProxy s_devices;

        private static int Main(string[] args)
        {
            s_storage = new StorageProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            s_lister = new StorageProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var plain = new StorageProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            s_devices = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3)));
            if (args.Length == 1 && args[0] == "hot-plug")
                return new HotPlug(s_storage, s_devices).Run() ? 0 : 1;
            if (args.Length == 2 && args[0] == "volumes-device")
                return OnlyWhatHasADriver(ulong.Parse(args[1])) ? 0 : 1;
            var isAgain = args.Length == 1 && args[0] == "volumes-again";

            if (!Check(Eventually(AllAreThere), "not every volume was found"))
            {
                ListAll();
                return 1;
            }

            if (args.Length == 1 && args[0] == "volumes-there")
                return 0;
            var ok = isAgain ? Again() : First(plain);
            return ok ? 0 : 1;
        }

        private static bool First(StorageProxy plain)
        {
            ListAll();
            var ok = Check(Eventually(FindsTheBootVolume), "the boot disk's EFI system partition was not found");
            ok &= Check(OnlyTheRole(plain), "a caller without the role opened a volume, or saw one");
            foreach (var expected in s_expected)
                ok &= WithVolume(expected, volume => Works(volume, expected));
            if (ok)
                Debug.Print("every volume was found, read and written within its bounds");
            ok = ok && Check(KeepsNothing(), "requests cost capabilities");
            ok = ok && Check(ComesAndGoes(), "volumes did not go and come back with their disk's driver");
            if (ok)
                Debug.Print("volumes went and came back with their disk's driver");
            return ok;
        }

        // Storage was killed after everything had been flushed.
        private static bool Again()
        {
            var ok = true;
            foreach (var expected in s_expected)
                ok &= WithVolume(expected, volume => Check(volume.Holds(FlushedAt, FlushedBlocks, !expected.IsReadOnly), volume.Name + " lost what was flushed"));

            // Written, and never flushed: these by the interval, which has passed when this ends,
            ok &= WriteAll(TimedAt);
            Thread.Sleep(2 * IntervalNanoseconds / 1_000_000);
            Debug.Print("the interval has passed");
            Thread.Sleep(IntervalNanoseconds / 1_000_000);

            // and these by Storage's own end.
            ok &= WriteAll(LeftAt);
            if (ok)
                Debug.Print("a restarted Storage found everything again");
            return ok;
        }

        private static bool WriteAll(ulong block)
        {
            var ok = true;
            foreach (var expected in s_expected)
            {
                if (!expected.IsReadOnly)
                    ok &= WithVolume(expected, volume => Check(volume.Write(block, FewBlocks) == Status.Ok, volume.Name + " could not be written to"));
            }

            return ok;
        }

        private static bool Works(Volume volume, Expected expected)
        {
            var last = volume.Blocks - 1;
            var status = volume.Device.GetGeometry(out var blocks, out var blockBytes, out var maxBlocks, out var isReadOnly);
            var ok = Check(status == Status.Ok && blocks == expected.Blocks && blockBytes == expected.BlockBytes && isReadOnly == expected.IsReadOnly,
                volume.Name + " has another geometry");
            // Not its first block: a filesystem's own, on the disk without a table.
            ok &= Check(volume.Holds(1, maxBlocks < 200 ? maxBlocks : 200, false) && volume.Holds(last, 1, false), volume.Name + " did not give what the host wrote");
            ok &= Check(volume.Ask(last, 2) == Status.InvalidArgument && volume.Ask(volume.Blocks, 1) == Status.InvalidArgument
                && volume.Ask(ulong.MaxValue, 1) == Status.InvalidArgument && volume.Ask(ulong.MaxValue - expected.FirstBlock, 1) == Status.InvalidArgument
                && volume.Ask(0, 0) == Status.InvalidArgument && volume.Ask(0, maxBlocks + 1) == Status.InvalidArgument, volume.Name + " reaches past its end");
            if (expected.IsReadOnly)
                return ok & Check(volume.Write(FlushedAt, 1) == Status.MissingRights, volume.Name + " is read-only but took a write");
            ok &= Check(volume.Write(FlushedAt, 4) == Status.Ok && volume.Device.Barrier() == Status.Ok && volume.Write(FlushedAt, FlushedBlocks) == Status.Ok
                && volume.Write(last, 1) == Status.Ok && volume.Write(last, 2) == Status.InvalidArgument && volume.Write(volume.Blocks, 1) == Status.InvalidArgument
                && volume.Holds(FlushedAt, FlushedBlocks, true) && volume.Holds(FlushedAt - 1, 1, false) && volume.Holds(FlushedAt + FlushedBlocks, 1, false)
                && volume.Device.Flush() == Status.Ok, volume.Name + " did not keep what was written");
            return ok;
        }

        private static bool OnlyTheRole(StorageProxy plain)
        {
            Find(s_expected[0], out var name);
            return plain.OpenVolume(name, out _) == Status.MissingRights && s_lister.OpenVolume(name, out _) == Status.MissingRights
                && plain.NextVolume(0, out _, out _, out _, out _, out _, out _, out _, out _, out _) == Status.MissingRights
                && s_lister.NextVolume(0, out _, out _, out _, out _, out _, out _, out _, out _, out _) == Status.Ok
                && s_storage.OpenVolume("nothing.p1", out _) == Status.NotFound
                // The disks themselves are Storage's alone.
                && s_devices.NextPublished(0, out _, out _, out _, out _) == Status.MissingRights;
        }

        // This program's heap may grow, and each run of its pages is a capability; a leak would be one or more for each request.
        private static bool KeepsNothing()
        {
            CurrentProcess.CapabilitiesHeld(out var before);
            var ok = WithVolume(s_expected[0], volume =>
            {
                for (var i = 0; i < ManyRequests; i++)
                {
                    if (volume.Ask((ulong)i, i % 2 == 0 ? 1 : 0u) != (i % 2 == 0 ? Status.Ok : Status.InvalidArgument))
                        return false;
                }

                return true;
            });
            for (var i = 0; ok && i < ManyRequests; i++)
                ok = WithVolume(s_expected[1], _ => true);
            CurrentProcess.CapabilitiesHeld(out var after);
            Debug.Print("two rounds of " + ManyRequests + " requests: " + before + " capabilities before, " + after + " after");
            return ok && after < before + ManyRequests / 100;
        }

        // Its driver dies: the session ends, the watcher hears of it, and the volume is there again with what was flushed.
        private static bool ComesAndGoes()
        {
            var changed = Notification.Create(out _);
            var signaller = changed.ForSignalling(out _);
            var ok = s_storage.WatchVolumes(signaller) == Status.Ok && changed.Wait(WaitNanoseconds, out _) == Status.Ok;
            signaller.Close();
            foreach (var driver in new[] { "virtio-blk", "nvme", "ahci" })
            {
                var expected = FirstOf(driver, out var name);
                ulong before = 0;
                if (expected == null || !Find(expected, out name, out before) || s_storage.OpenVolume(name, out var session) != Status.Ok)
                    return false;
                var volume = new Volume(name, expected.FirstBlock, expected.Blocks, expected.BlockBytes, session);
                ok &= Check(s_devices.Kill(driver) == Status.Ok, "it was not killed");
                ok &= Check(Eventually(() => volume.Ask(0, 1) == Status.DeviceRemoved), "the session did not end");
                ok &= Check(changed.Wait(WaitNanoseconds, out _) == Status.Ok, "the watcher heard nothing");
                volume.Close();
                // The one that went can be listed a moment longer.
                ok &= Check(Eventually(() => Find(expected, out _, out var number) && number > before && AllAreThere()), "not every volume came back");
                foreach (var each in s_expected)
                {
                    ok = ok && Check(WithVolume(each, again => again.Holds(FlushedAt, FlushedBlocks, !each.IsReadOnly)),
                        "'" + each.Label + "' at " + each.FirstBlock + " cannot be opened, or lacks what was flushed");
                }

                if (!ok)
                {
                    Debug.Print("the volumes of " + driver + " did not come back as they were");
                    return false;
                }
            }

            changed.Close();
            return ok;
        }

        private static Expected FirstOf(string driver, out string name)
        {
            name = string.Empty;
            foreach (var expected in s_expected)
            {
                if (Find(expected, out name) && name.StartsWith(driver))
                    return expected;
            }

            return null;
        }

        // sgdisk made it, not this project.
        private static bool FindsTheBootVolume()
        {
            const string efiSystem = "C12A7328-F81F-11D2-BA4B-00A0C93EC93B";
            for (ulong last = 0; s_lister.NextVolume(last, out last, out _, out var type, out _, out _, out _, out var blocks, out _, out _) == Status.Ok;)
            {
                if (type == efiSystem && blocks != 0)
                    return true;
            }

            return false;
        }

        // Device was killed just now (#164), and every disk's driver with it. Storage may list the volumes from before a moment longer, but must
        // open none of them.
        private static bool OnlyWhatHasADriver(ulong killedAt)
        {
            var isStale = false;
            var ok = Eventually(() =>
            {
                var old = 0;
                for (ulong last = 0; s_lister.NextVolume(last, out last, out var name, out _, out _, out _, out _, out _, out _, out _) == Status.Ok;)
                {
                    if (last > killedAt || name.StartsWith("initrd"))
                        continue;
                    old++;
                    if (s_storage.OpenVolume(name, out var session) != Status.Ok)
                        continue;
                    session.Close();
                    // Its name may be another's by now, and that one was opened.
                    isStale |= s_lister.NextVolume(last - 1, out var number, out _, out _, out _, out _, out _, out _, out _, out _) == Status.Ok && number == last;
                }

                return isStale || (old == 0 && AllAreThere());
            });
            ok = Check(ok, "the volumes did not come back with Device") && Check(!isStale, "a volume was opened whose disk has no driver");
            if (ok)
                Debug.Print("no volume was opened while its disk had no driver");
            return ok;
        }

        private static bool AllAreThere()
        {
            foreach (var expected in s_expected)
            {
                if (!Find(expected, out _))
                    return false;
            }

            return true;
        }

        private static bool Find(Expected expected, out string name) => Find(expected, out name, out _);

        private static bool Find(Expected expected, out string name, out ulong number)
        {
            for (number = 0; s_lister.NextVolume(number, out number, out name, out var type, out var id, out var label, out var first, out var blocks, out var blockBytes,
                out var isReadOnly) == Status.Ok;)
            {
                if (id == expected.Id && type == expected.Type && label == expected.Label && first == expected.FirstBlock && blocks == expected.Blocks
                    && blockBytes == expected.BlockBytes && isReadOnly == expected.IsReadOnly)
                    return true;
            }

            return false;
        }

        private static void ListAll()
        {
            for (ulong last = 0; s_lister.NextVolume(last, out last, out var name, out _, out var id, out var label, out var first, out var blocks, out _, out _) == Status.Ok;)
                Debug.Print("volume " + name + " '" + label + "' " + id + ": " + blocks + " blocks at " + first);
        }

        private static bool WithVolume(Expected expected, System.Func<Volume, bool> check)
        {
            if (!Find(expected, out var name) || s_storage.OpenVolume(name, out var session) != Status.Ok)
                return Check(false, "volume '" + expected.Label + "' " + expected.Id + " could not be opened");
            var volume = new Volume(name, expected.FirstBlock, expected.Blocks, expected.BlockBytes, session);
            var ok = check(volume);
            volume.Close();
            return ok;
        }

        private static bool Eventually(System.Func<bool> condition)
        {
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                if (condition())
                    return true;
                Thread.Sleep(20);
            }

            return false;
        }

        private static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print(failure);
            return condition;
        }

        private sealed class Expected
        {
            public Expected(string id, string type, string label, ulong firstBlock, ulong blocks, uint blockBytes, bool isReadOnly)
            {
                Id = id;
                Type = type;
                Label = label;
                FirstBlock = firstBlock;
                Blocks = blocks;
                BlockBytes = blockBytes;
                IsReadOnly = isReadOnly;
            }

            public string Id { get; }

            public string Type { get; }

            public string Label { get; }

            public ulong FirstBlock { get; }

            public ulong Blocks { get; }

            public uint BlockBytes { get; }

            public bool IsReadOnly { get; }
        }
    }
}
