using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DeviceTests
{
    /// <summary>
    /// The disk drivers on QEMU's devices (#70). Initial handles: 3 Device (admin), 4 Device (Storage), 5 Device (no role). The host
    /// made each disk (BlockDeviceTests): its first sector names it, and the rest holds a pattern of its own. Only a disk with such a
    /// name is written to, since the machine's boot disk is there too. What is written here the host looks for afterwards.
    /// </summary>
    internal static class StorageChecks
    {
        private const int SectorBytes = 512;
        private const string Name = "DKDISK";
        private const int Disks = 6;
        private const uint MaxListed = 256;
        private const ulong ChangedSector = 1024;           // to twice the largest request, inverted
        private const int BufferPages = 32;
        private const int ManyRequests = 1500;              // more than the capabilities any driver has

        private static readonly string[] s_drivers = { "virtio-blk", "nvme", "ahci" };

        public static int Run(DeviceManagerProxy admin)
        {
            var storage = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var plain = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var disks = WaitFor(admin, storage, null, Disks);
            if (!Program.Check(disks != null, "not all of the host's disks were published"))
                return 1;

            var ok = true;
            foreach (var disk in disks)
                ok &= Reads(disk) && Writes(disk) && Refusals(disk) && Only(admin, plain, disk);
            ok &= Program.Check(storage.List(0, out _, out _, out _, out _) == Status.MissingRights, "the Storage role is an admin's too");
            if (ok)
                Debug.Print("every disk was read and written, and refused what it should");

            ok = ok && KeepsNothing(disks);
            foreach (var driver in s_drivers)
                ok = ok && ComesBack(admin, storage, driver, isKilled: true) && ComesBack(admin, storage, driver, isKilled: false);
            if (ok)
                Debug.Print("every disk was there again after its driver was killed, and reloaded");
            return ok ? 0 : 1;
        }

        // All `count` of the host's disks, or those of one driver; null when they do not appear.
        private static List<Disk> WaitFor(DeviceManagerProxy admin, DeviceManagerProxy storage, string only, int count)
        {
            List<Disk> found = null;
            var isThere = Program.Eventually(() =>
            {
                found = Find(admin, storage, only);
                if (found.Count == count)
                    return true;
                Close(found);           // or each look would keep some of this process's capabilities
                return false;
            });
            return isThere ? found : null;
        }

        private static void Close(List<Disk> disks)
        {
            foreach (var disk in disks)
                disk.Close();
        }

        // The host's disks among all those published. Every one can be read, the boot disk as well.
        private static List<Disk> Find(DeviceManagerProxy admin, DeviceManagerProxy storage, string only)
        {
            var found = new List<Disk>();
            for (uint i = 0; i < MaxListed && admin.NodeAt(i, out _, out _, out _, out var driver, out var name) == Status.Ok; i++)
            {
                if (name.Length == 0 || !IsDiskDriver(driver) || (only != null && driver != only))
                    continue;
                var status = storage.OpenSession(name, out var session);
                if (status != Status.Ok)
                {
                    Debug.Print(name + " could not be opened: " + (ulong)status);
                    continue;
                }

                var disk = new Disk(name, driver, session);
                if (disk.Open(out status))
                    found.Add(disk);
                else
                    disk.Close();
                if (status != Status.Ok)
                    Debug.Print(name + " could not be read: " + (ulong)status);
            }

            return found;
        }

        private static bool IsDiskDriver(string driver)
        {
            foreach (var known in s_drivers)
            {
                if (known == driver)
                    return true;
            }

            return false;
        }

        private static bool Reads(Disk disk)
        {
            Debug.Print(disk.Name + " is disk " + disk.Number + ": " + disk.Sectors + " sectors in blocks of " + disk.BlockBytes + (disk.IsReadOnly ? ", read-only" : string.Empty));
            var most = disk.MaxBlocks * disk.BlockBytes / SectorBytes;
            // The start, the middle in the largest piece there is, a piece that is no whole number of pages, and the end.
            var ok = disk.Holds(disk.PerBlock, disk.PerBlock, false) && disk.Holds(disk.Sectors / 2, most, false)
                && disk.Holds(disk.Sectors / 4, most - disk.PerBlock, false) && disk.Holds(disk.Sectors - most, most, false);
            return Program.Check(ok, disk.Name + " did not give what the host wrote");
        }

        // Two of the largest pieces, and the last block.
        private static bool Writes(Disk disk)
        {
            if (disk.IsReadOnly)
                return Program.Check(disk.Write(ChangedSector, disk.PerBlock) == Status.MissingRights && disk.Holds(ChangedSector, disk.PerBlock, false),
                    disk.Name + " is read-only but was written to");
            var most = disk.MaxBlocks * disk.BlockBytes / SectorBytes;
            var ok = disk.Write(ChangedSector, most) == Status.Ok && disk.Write(ChangedSector + most, most) == Status.Ok
                && disk.Write(disk.Sectors - disk.PerBlock, disk.PerBlock) == Status.Ok && disk.Device.Flush() == Status.Ok;
            ok &= disk.Holds(ChangedSector, most, true) && disk.Holds(ChangedSector + most, most, true) && disk.Holds(disk.Sectors - disk.PerBlock, disk.PerBlock, true);
            ok &= disk.Holds(ChangedSector - disk.PerBlock, disk.PerBlock, false) && disk.Holds(ChangedSector + 2 * most, disk.PerBlock, false);
            return Program.Check(ok, disk.Name + " did not keep what was written");
        }

        private static bool Refusals(Disk disk)
        {
            var blocks = disk.Sectors / disk.PerBlock;
            var ok = disk.Ask(blocks, 1, BufferPages) == Status.InvalidArgument && disk.Ask(blocks - 1, 2, BufferPages) == Status.InvalidArgument
                && disk.Ask(ulong.MaxValue, 1, BufferPages) == Status.InvalidArgument && disk.Ask(0, 0, BufferPages) == Status.InvalidArgument
                && disk.Ask(0, disk.MaxBlocks + 1, BufferPages + 1) == Status.InvalidArgument && disk.Ask(0, 4096 / disk.BlockBytes + 1, 1) == Status.InvalidArgument;
            // Something that is no memory at all, and nothing.
            var notification = Notification.Create(out _);
            var wrong = new Capability(notification.Handle).Duplicate(Rights.Signal | Rights.Transfer, out _);
            ok &= disk.Device.Read(0, 1, new MemoryObject(wrong.Handle), out var returned) == Status.WrongType && !returned.IsValid;
            ok &= disk.Device.Read(0, 1, default, out returned) != Status.Ok && !returned.IsValid;
            wrong.Close();
            notification.Close();
            return Program.Check(ok && disk.Holds(disk.PerBlock, disk.PerBlock, false), disk.Name + " took a request that it should refuse");
        }

        private static bool Only(DeviceManagerProxy admin, DeviceManagerProxy plain, Disk disk) =>
            Program.Check(admin.OpenSession(disk.Name, out _) == Status.MissingRights && plain.OpenSession(disk.Name, out _) == Status.MissingRights,
                disk.Name + " was opened by a caller without the Storage role");

        // Neither this process nor the drivers may run out of anything.
        private static bool KeepsNothing(List<Disk> disks)
        {
            CurrentProcess.CapabilitiesHeld(out var before);
            foreach (var driver in s_drivers)
            {
                Disk disk = null;
                foreach (var candidate in disks)
                    disk = candidate.Driver == driver ? candidate : disk;
                var started = Clock.MonotonicNanoseconds;
                for (var i = 0; i < ManyRequests; i++)
                {
                    // Every other one is refused, and gives its memory back all the same.
                    if (disk.Ask(0, i % 2 == 0 ? 1 : 0u, 1) != (i % 2 == 0 ? Status.Ok : Status.InvalidArgument))
                        return Program.Check(false, disk.Name + " stopped working after " + i + " requests");
                }

                Debug.Print(driver + ": " + ManyRequests + " requests in " + (Clock.MonotonicNanoseconds - started) / 1_000_000 + " ms");
            }

            CurrentProcess.CapabilitiesHeld(out var after);
            return Program.Check(before == after, "requests cost this process " + (long)(after - before) + " capabilities");
        }

        // The old sessions end, and each of its disks is published again under its name, with what was written.
        private static bool ComesBack(DeviceManagerProxy admin, DeviceManagerProxy storage, string driver, bool isKilled)
        {
            var before = Find(admin, storage, driver);
            var how = isKilled ? "killed" : "reloaded";
            if (!Program.Check(before.Count != 0 && (isKilled ? admin.Kill(driver) : admin.Reload(driver)) == Status.Ok, driver + " could not be " + how))
                return false;
            foreach (var disk in before)
            {
                if (!Program.Check(Program.Eventually(() => disk.Device.Flush() is Status.PeerDied or Status.DeviceRemoved or Status.InvalidHandle),
                    "a session to " + disk.Name + " outlived its driver, " + how))
                    return false;
            }

            Close(before);
            var after = WaitFor(admin, storage, driver, before.Count);
            if (!Program.Check(after != null, "a disk of " + driver + " did not come back, " + how))
                return false;
            foreach (var disk in after)
            {
                var changed = !disk.IsReadOnly;
                if (!Program.Check(disk.Holds(ChangedSector, disk.PerBlock, changed) && disk.Holds(disk.PerBlock, disk.PerBlock, false)
                    && (!changed || disk.Write(ChangedSector, disk.PerBlock) == Status.Ok), disk.Name + " did not work after its driver was " + how))
                    return false;
            }

            Close(after);
            return true;
        }

        // One of the host's disks. Its places here are sectors of 512 bytes, whatever its blocks are.
        private sealed class Disk
        {
            private readonly Endpoint _session;

            public Disk(string name, string driver, Endpoint session)
            {
                _session = session;
                Name = name;
                Driver = driver;
                Device = new BlockDeviceProxy(session);
            }

            public string Name { get; }

            public string Driver { get; }

            public BlockDeviceProxy Device { get; }

            public int Number { get; private set; }

            public ulong Sectors { get; private set; }

            public uint BlockBytes { get; private set; }

            public uint MaxBlocks { get; private set; }

            public bool IsReadOnly { get; private set; }

            public uint PerBlock => BlockBytes / SectorBytes;

            public void Close() => _session.Close();

            /// <summary>Whether it is one of the host's.</summary>
            public bool Open(out Status status)
            {
                status = Device.GetGeometry(out var blocks, out var blockBytes, out var maxBlocks, out var isReadOnly);
                if (status != Status.Ok)
                    return false;
                BlockBytes = blockBytes;
                Sectors = blocks * PerBlock;
                MaxBlocks = maxBlocks;
                IsReadOnly = isReadOnly;
                var first = Read(0, PerBlock, out status);
                if (first == null)
                    return false;
                for (var i = 0; i < StorageChecks.Name.Length; i++)
                {
                    if (first[i] != StorageChecks.Name[i])
                        return false;
                }

                Number = first[StorageChecks.Name.Length];
                return true;
            }

            /// <summary>Whether the sectors hold the host's pattern, or what <see cref="Write"/> puts there.</summary>
            public bool Holds(ulong sector, uint count, bool isChanged)
            {
                var data = Read(sector, count, out _);
                for (var i = 0; data != null && i < data.Length; i++)
                {
                    if (data[i] != Pattern(sector, i, isChanged))
                        return false;
                }

                return data != null;
            }

            public Status Write(ulong sector, uint count)
            {
                var data = new byte[(int)count * SectorBytes];
                for (var i = 0; i < data.Length; i++)
                    data[i] = Pattern(sector, i, true);
                var buffer = PageBuffer.Allocate(BufferPages, out var status);
                if (buffer == null)
                    return status;
                buffer.Write(0, data);
                status = Device.Write(sector / PerBlock, count / PerBlock, buffer.Detach(), out var returned);
                return returned.Close() == Status.Ok ? status : Status.InvalidHandle;
            }

            /// <summary>A read by blocks whose data does not matter; InvalidHandle when its memory did not come back.</summary>
            public Status Ask(ulong block, uint count, int pages)
            {
                var buffer = PageBuffer.Allocate(pages, out var status);
                if (buffer == null)
                    return status;
                status = Device.Read(block, count, buffer.Detach(), out var returned);
                return returned.Close() == Status.Ok ? status : Status.InvalidHandle;
            }

            private byte[] Read(ulong sector, uint count, out Status status)
            {
                var buffer = PageBuffer.Allocate(BufferPages, out status);
                if (buffer == null)
                    return null;
                status = Device.Read(sector / PerBlock, count / PerBlock, buffer.Detach(), out var returned);
                if (status != Status.Ok)
                {
                    returned.Close();
                    return null;
                }

                buffer = PageBuffer.Open(returned, out status);
                if (buffer == null)
                    return null;
                var data = new byte[(int)count * SectorBytes];
                status = buffer.Read(0, data);
                buffer.Close();
                return data;
            }

            // As BlockDeviceTests writes it.
            private byte Pattern(ulong sector, int offset, bool isChanged)
            {
                var value = (byte)((sector + (ulong)(offset / SectorBytes)) * 31 + (ulong)(offset % SectorBytes) * 7 + (ulong)Number);
                return isChanged ? (byte)~value : value;
            }
        }
    }
}
