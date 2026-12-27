using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.VolumeTests
{
    /// <summary>
    /// Disks that come and go (#72). Each line ending in "now" has the host do something: plug the disk in, press its slot's button, or
    /// pull it out. One more disk stays, and is written to and read back throughout.
    /// </summary>
    internal sealed class HotPlug
    {
        private const ulong WaitNanoseconds = 60_000_000_000;

        // In each volume, in blocks; the host knows them too.
        private const ulong FlushedAt = 16;
        private const ulong PressedAt = 48;
        private const ulong EjectedAt = 56;
        private const ulong RefusedAt = 72;
        private const ulong PulledAt = 100;
        private const uint FewBlocks = 3;

        private const string Steady = "steady";
        private const ulong FirstBlock = 64;
        private const ulong Blocks = 3000;
        private const uint BlockBytes = 512;

        private readonly StorageProxy _storage;
        private readonly DeviceManagerProxy _devices;
        private volatile bool _isDone;
        private volatile bool _hasFailed;
        private ulong _rounds;

        public HotPlug(StorageProxy storage, DeviceManagerProxy devices)
        {
            _storage = storage;
            _devices = devices;
        }

        public bool Run()
        {
            var steady = Await(Steady);
            var worker = steady == null ? null : Thread.Start(() => KeepBusy(steady));
            if (worker == null)
                return false;
            var ok = true;
            foreach (var disk in new[] { "virtio", "nvme" })
                ok = ok && ComesAndGoes(disk);
            _isDone = true;
            worker.Join();
            steady.Close();
            Debug.Print("the disk that stayed: " + _rounds + " rounds" + (_hasFailed ? ", then it failed" : string.Empty));
            return ok && !_hasFailed && _rounds != 0;
        }

        private bool ComesAndGoes(string disk)
        {
            // The button at the slot, or the firmware's word where that has the slots.
            var volume = PlugIn(disk);
            if (volume == null || !Check(volume.Holds(FlushedAt, 4, false), disk + " does not hold what the host wrote")
                || !Check(volume.Write(FlushedAt, FewBlocks) == Status.Ok && volume.Device.Flush() == Status.Ok, disk + " could not be written to")
                || !Check(volume.Write(PressedAt, FewBlocks) == Status.Ok, disk + " took no write that waits in the cache"))
                return false;
            Debug.Print(disk + ": press the button now");
            if (!Leaves(volume, disk))
                return false;
            Debug.Print(disk + " left in order");

            // An administrator, who can do so where the system has the slots itself.
            volume = PlugIn(disk);
            if (volume == null || !Check(volume.Holds(FlushedAt, FewBlocks, true) && volume.Holds(PressedAt, FewBlocks, true), disk + " lost what was written")
                || !Check(volume.Write(EjectedAt, FewBlocks) == Status.Ok, disk + " took no second write"))
                return false;
            var device = volume.Name.Substring(0, volume.Name.LastIndexOf('.'));
            if (disk == "virtio" && !StaysUnlessWritten(volume, device, disk))
                return false;
            var status = Eject(device);
            var isNative = status != Status.NotImplemented;
            if (!isNative)
                Debug.Print(disk + ": press the button now");
            else if (!Check(status == Status.Ok, disk + " could not be ejected: " + ((ulong)status).ToString()))
                return false;
            if (!Leaves(volume, disk))
                return false;
            Debug.Print(disk + (isNative ? " was ejected" : " left in order"));
            if (!Check(Eventually(() => Eject(device) == Status.NotFound), disk + " is still there"))
                return false;

            // QEMU tells nobody when a card is pulled out of a slot that is the firmware's.
            if (isNative)
            {
                volume = PlugIn(disk);
                if (volume == null || !Check(volume.Write(PulledAt, FewBlocks) == Status.Ok, disk + " took no third write"))
                    return false;
                Debug.Print(disk + ": pull it out now");
                var end = Clock.MonotonicNanoseconds + WaitNanoseconds;
                while (Clock.MonotonicNanoseconds < end && volume.Write(PulledAt, FewBlocks) == Status.Ok && volume.Device.Flush() == Status.Ok)
                {
                }

                if (!Leaves(volume, disk))
                    return false;
                Debug.Print(disk + " was pulled out");
            }

            if (!isNative && !IsSwapped(disk))
                return false;
            volume = isNative ? PlugIn(disk) : Await(disk);
            var isWhole = volume != null && Check(volume.Holds(FlushedAt, FewBlocks, true) && volume.Holds(PressedAt, FewBlocks, true)
                && volume.Holds(EjectedAt, FewBlocks, true) && volume.Holds(1, 8, false), disk + " did not come back as it was");
            volume?.Close();
            if (isWhole)
                Debug.Print(disk + " came back every time");
            return isWhole;
        }

        // Pulled out behind the firmware's back, and plugged in anew, which it does announce (#159): the old one has to go for that.
        private bool IsSwapped(string disk)
        {
            var volume = PlugIn(disk);
            if (volume == null)
                return false;
            Debug.Print(disk + ": swap it now");
            var isGone = Check(Eventually(() => volume.Ask(0, 1) == Status.DeviceRemoved), disk + " is still there after it was swapped");
            volume.Close();
            if (isGone)
                Debug.Print(disk + " was swapped");
            return isGone;
        }

        // The host has the disk refuse this block once. Where the firmware has the slots there is nothing to see.
        private bool StaysUnlessWritten(Volume volume, string device, string disk)
        {
            if (!Check(volume.Write(RefusedAt, FewBlocks) == Status.Ok, disk + " took no write that is to fail"))
                return false;
            var status = Eject(device);
            if (status == Status.NotImplemented)
                return true;
            if (!Check(status == Status.WouldBlock, disk + " was ejected with a block unwritten: " + ((ulong)status).ToString())
                || !Check(volume.Holds(RefusedAt, FewBlocks, true) && volume.Device.Flush() == Status.Ok && volume.Write(EjectedAt, FewBlocks) == Status.Ok, disk + " did not stay in use"))
                return false;
            Debug.Print(disk + " stayed, as it could not be written to");
            return true;
        }

        private Volume PlugIn(string disk)
        {
            Debug.Print(disk + ": plug it in now");
            return Await(disk);
        }

        private Status Eject(string device)
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var theirs = done.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = _devices.Eject(device, theirs);
                theirs.Close();
            }

            ulong answer = 0;
            if (status == Status.Ok)
                status = done.Wait(WaitNanoseconds, out answer);
            done.Close();
            return status != Status.Ok || answer == IDeviceManager.EjectedBit ? status : Status.WouldBlock;
        }

        // Its sessions end, and it is listed no more.
        private bool Leaves(Volume volume, string disk)
        {
            var ok = Check(Eventually(() => volume.Ask(0, 1) == Status.DeviceRemoved), disk + " still answers");
            volume.Close();
            return ok && Check(Eventually(() => !Find(disk, out _)), disk + " is still listed");
        }

        private void KeepBusy(Volume volume)
        {
            while (!_isDone && !_hasFailed)
            {
                var at = _rounds % (Blocks - FewBlocks);
                _hasFailed = volume.Write(at, FewBlocks) != Status.Ok || !volume.Holds(at, FewBlocks, true) || (_rounds % 16 == 0 && volume.Device.Flush() != Status.Ok);
                _rounds++;
                Thread.Sleep(1);
            }
        }

        private Volume Await(string label)
        {
            Endpoint session = default;
            var name = string.Empty;
            var isOpen = Eventually(() => Find(label, out name) && _storage.OpenVolume(name, out session) == Status.Ok);
            return Check(isOpen, "no volume '" + label + "' came") ? new Volume(name, FirstBlock, Blocks, BlockBytes, session) : null;
        }

        private bool Find(string wanted, out string name)
        {
            for (ulong last = 0; _storage.NextVolume(last, out last, out name, out _, out _, out var label, out _, out _, out _, out _) == Status.Ok;)
            {
                if (label == wanted)
                    return true;
            }

            return false;
        }

        private static bool Eventually(System.Func<bool> condition)
        {
            var end = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < end)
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
    }
}
