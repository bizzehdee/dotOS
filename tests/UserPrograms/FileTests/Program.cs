using System;
using System.Runtime.CompilerServices;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.FileTests
{
    /// <summary>
    /// The FileSystem subsystem in the guest (#75), on a volume behind virtio-blk and one behind nvme. Initial handles: 3 FileSystem as an
    /// admin, which is <c>/</c>, 4 FileSystem without a role, 5 Device as an admin. "files" checks everything; Init then kills FileSystem, and
    /// "after-filesystem" finds what was flushed; then Storage, and "after-storage" does the same; then Device, and "after-device" also leaves something for the end. Each line
    /// ending in "now" has the host do something.
    /// </summary>
    internal static class Program
    {
        private const ulong WaitNanoseconds = 60_000_000_000;
        private const FileRights ReadWrite = FileRights.Read | FileRights.Write;
        private const int ManyRounds = 1500;            // more than FileSystem and its driver may have capabilities
        private const int BigBytes = 150_000;
        private const int SlowCallers = 5;              // more than one volume may keep busy
        private const string Volumes = "/Volumes/";
        private const string Kept = "kept/deep/file";

        private static OpenedDirectory s_top;
        private static FileSystemProxy s_admin;
        private static DeviceManagerProxy s_devices;
        private static Lock s_lock;
        private static volatile int s_slowDone;

        private static int Main(string[] args)
        {
            var top = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            s_top = new OpenedDirectory(top);
            s_admin = new FileSystemProxy(top);
            var plain = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            s_devices = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            if (args[0] == "fat")
                return Fat.Run(s_top, s_admin, s_devices) ? 0 : 1;
            if (args[0] == "hot-plug")
                return HotPlug.Run(s_top, s_admin, s_devices) ? 0 : 1;
            if (args[0] == "system")
                return SystemVolume.Run(s_top, s_admin, args[1], ulong.Parse(args[2])) ? 0 : 1;
            string virtio = null, nvme = null;
            if (!Check(Eventually(() => (virtio = Find("virtio-blk")) != null && (nvme = Find("nvme")) != null), "the volumes were not mounted"))
                return 1;
            var ok = args[0] == "files" ? First(plain, virtio, nvme)
                : Check(CameBack(ulong.Parse(args[1])), "not every volume came back") && (Again(virtio, args[0]) & Again(nvme, args[0]));
            if (ok)
                Debug.Print(args[0] + ": everything was as it should be");
            return ok ? 0 : 1;
        }

        private static bool First(Endpoint plain, string virtio, string nvme)
        {
            var ok = true;
            foreach (var volume in new[] { virtio, nvme })
                ok = ok && Check(Works(volume), volume + " does not work");
            ok = ok && Check(Refuses(plain, virtio), "something was not refused");
            ok = ok && Check(KeepsNothing(virtio), "requests cost something");
            ok = ok && Check(IsNotHeldUp(nvme, virtio), "a slow volume held up another");
            ok = ok && Check(Keep(virtio) && Keep(nvme), "something could not be flushed");
            ok = ok && Check(SurvivesDriver(ref virtio, "test-fs", Status.PeerDied) && SurvivesDriver(ref nvme, "test-fs", Status.PeerDied), "a volume did not come back with its driver");
            ok = ok && Check(SurvivesDriver(ref virtio, "virtio-blk", Status.DeviceRemoved), "a volume did not come back with its disk's driver");
            return ok && Check(ComesAndGoes(nvme, virtio), "a volume did not come back with its disk");
        }

        // A volume's number is when it was mounted: each of these again since something was killed (#161).
        private static bool CameBack(ulong killedAt) => Eventually(() =>
        {
            var isBack = true;
            foreach (var name in new[] { "virtio-blk", "nvme", "initrd" })
            {
                var found = false;
                for (ulong last = 0; s_admin.NextVolume(last, out last, out var path, out _, out _, out _, out _, out _) == Status.Ok;)
                    found |= last > killedAt && path.StartsWith(Volumes + name);
                isBack &= found;
            }

            return isBack;
        });

        private static bool Again(string volume, string part)
        {
            // A driver whose Storage has died goes on with what it has in memory until FileSystem has looked, but it can store nothing.
            var ok = Check(Eventually(() => s_top.OpenDirectory(volume, FileRights.Read, out var top) == Status.Ok && Flushes(top)), volume + " cannot be flushed")
                && Check(IsKept(volume), volume + " lost what was flushed")
                && Check(Eventually(() => s_top.Stat("/Volumes/initrd.p0/init", out var init) == Status.Ok && init.Length != 0), "the initrd's files are not there");
            if (part == "after-device")
                ok &= Check(Put(volume + "/left", "left until the end on a volume"), volume + " takes nothing more");       // and never flushed
            return ok;
        }

        // Every kind of request.
        private static bool Works(string volume)
        {
            if (s_top.OpenDirectory(volume, ReadWrite, out var top) != Status.Ok)
                return false;
            var data = Pattern(BigBytes, 3);
            OpenedFile file = null;
            var ok = Is(top.MakeDirectory("a")) && Is(top.MakeDirectory("a/b")) && Is(top.MakeDirectory("a"), Status.AlreadyExists)
                && Is(top.OpenFile("a/b/big", ReadWrite, FileCreation.Always, out file)) && Is(file.Write(data)) && Is(file.Append(Pattern(10, 9)));
            if (!ok)
                return false;
            var read = new byte[BigBytes + 100];
            file.Seek(0);
            ok = Is(file.Read(read, out var got)) && got == BigBytes + 10 && Same(read, data, BigBytes) && read[BigBytes] == Pattern(1, 9)[0];
            ok = ok && Is(file.SetLength(5)) && Is(file.Length(out var length)) && length == 5;
            ok = ok && Is(top.Stat("a/b/big", out var entry)) && !entry.IsDirectory && entry.Length == 5 && entry.Modified >= entry.Created;
            // The boot loader's date is Time's at the latest when a clock's driver runs.
            ok = ok && Eventually(() => Is(file.SetLength(5)) && Is(top.Stat("a/b/big", out var now)) && now.Modified > 1_600_000_000_000_000_000);
            ok = ok && Is(top.Rename("a/b/big", "a/small")) && Is(top.Stat("a/b/big", out _), Status.NotFound) && Is(top.Rename("a", "a/b/c"), Status.InvalidArgument);
            ok = ok && List(volume + "/a") == "b/ small " && Is(top.Remove("a"), Status.NotEmpty);
            ok = ok && Is(top.Remove("a/small")) && Is(file.Length(out length)) && length == 5;
            file.Close();
            ok = ok && Is(top.Remove("a/b")) && Is(top.Remove("a")) && Is(top.Flush()) && List(volume) == string.Empty;
            top.Close();
            return ok;
        }

        private static bool Refuses(Endpoint plain, string volume)
        {
            var nobody = new FileSystemProxy(plain);
            var ok = Is(nobody.Open("/", FileRights.Read, FileCreation.Never, out _, out _), Status.MissingRights)
                && Is(nobody.NextVolume(0, out _, out _, out _, out _, out _, out _, out _), Status.MissingRights)
                && Is(nobody.Close(), Status.MissingRights);
            // The driver, which reaches everything on a volume, is FileSystem's alone.
            ok = ok && Is(s_devices.OpenSession("test-fs.0", out _), Status.MissingRights)
                && Is(s_devices.NextPublished(0, out _, out _, out _, out _), Status.MissingRights);

            OpenedDirectory app = null, reader = null;
            ok = ok && Put(volume + "/secret", "secret") && Is(s_top.MakeDirectory(volume + "/app")) && Is(s_top.OpenDirectory(volume + "/app", ReadWrite, out app))
                && Is(app.OpenDirectory("", FileRights.Read, out reader));
            if (!ok)
                return false;
            foreach (var path in new[] { "../secret", "/../secret", "..", "x/../../secret", volume + "/secret", "secret" })
                ok &= app.OpenFile(path, FileRights.Read, FileCreation.Never, out _) != Status.Ok && app.Remove(path) != Status.Ok;
            ok &= Is(reader.OpenFile("new", ReadWrite, FileCreation.Always, out _), Status.MissingRights) && Is(reader.MakeDirectory("new"), Status.MissingRights);
            // A copy of a session ends with it, also one that was given away.
            var copy = new FileSystemProxy(reader.Session);
            ok &= Is(new FileSystemProxy(app.Session).Close()) && Is(copy.Stat(string.Empty, out _, out _, out _, out _), Status.PeerDied) && Is(app.MakeDirectory("x"), Status.PeerDied);
            reader.Close();
            app.Close();
            return ok && Is(s_top.Remove(volume + "/secret")) && Is(s_top.Remove(volume + "/app"));
        }

        // A capability, a session or a node lost each time would use up what FileSystem or its driver may have.
        private static bool KeepsNothing(string volume)
        {
            if (!Put(volume + "/f", "text"))
                return false;
            CurrentProcess.CapabilitiesHeld(out var before);
            var into = new byte[4];
            for (var i = 0; i < ManyRounds; i++)
            {
                if (!Is(s_top.OpenFile(volume + "/f", ReadWrite, FileCreation.Never, out var file)) || !Is(file.Read(into, out var read)) || read != 4)
                    return false;
                file.Seek(0);
                if (!Is(file.Write(into)))
                    return false;
                file.Close();
                if (!Is(s_top.OpenFile(volume + "/none", ReadWrite, FileCreation.Never, out _), Status.NotFound))
                    return false;
            }

            CurrentProcess.CapabilitiesHeld(out var after);
            Debug.Print(ManyRounds + " rounds: " + before + " capabilities before, " + after + " after");
            return after < before + ManyRounds / 100 && Is(s_top.Remove(volume + "/f"));
        }

        private static bool IsNotHeldUp(string slow, string other)
        {
            for (var i = 0; i < SlowCallers; i++)
            {
                Thread.Start(() =>
                {
                    s_top.Stat(slow + "/slow", out _);
                    s_lock.Enter();
                    s_slowDone++;
                    s_lock.Exit();
                });
            }

            Thread.Sleep(200);
            var ok = true;
            for (var i = 0; i < 20; i++)
                ok = ok && Put(other + "/quick", "quick") && Is(s_top.Remove(other + "/quick"));
            ok = Check(ok && s_slowDone == 0, "the slow ones were done first");
            return Eventually(() => s_slowDone == SlowCallers) && ok;
        }

        private static bool Keep(string volume) => Is(s_top.MakeDirectory(volume + "/kept")) && Is(s_top.MakeDirectory(volume + "/kept/deep"))
            && Put(volume + "/" + Kept, volume) && Is(s_top.OpenDirectory(volume, FileRights.Read, out var top)) && Is(top.Flush());

        private static bool Flushes(OpenedDirectory directory)
        {
            var status = directory.Flush();
            directory.Close();
            return status == Status.Ok;
        }

        private static bool IsKept(string volume)
        {
            if (!Is(s_top.OpenFile(volume + "/" + Kept, FileRights.Read, FileCreation.Never, out var file)))
                return false;
            var bytes = new byte[100];
            var status = file.Read(bytes, out var read);
            file.Close();
            // Which virtio disk is which can change; the driver's name does not.
            var ok = status == Status.Ok && read == volume.Length;
            for (var i = 0; ok && i < Volumes.Length + 4; i++)
                ok = bytes[i] == volume[i];
            return ok;
        }

        // What was open ends with `expected`; the volume comes back, perhaps by another name, with what was flushed.
        private static bool SurvivesDriver(ref string volume, string driver, Status expected)
        {
            var name = volume;
            var prefix = name.StartsWith(Volumes + "nvme") ? "nvme" : "virtio-blk";
            // The one before may have killed this volume's driver as well, and it is still on its way back.
            OpenedFile file = null;
            if (!Eventually(() => s_top.OpenFile(name + "/" + Kept, ReadWrite, FileCreation.Never, out file) == Status.Ok) || !Is(s_devices.Kill(driver)))
                return false;
            var ended = Status.Ok;
            var ok = Eventually(() => (ended = file.Length(out _)) != Status.Ok) && Is(ended, expected);
            file.Close();
            ok = ok && Eventually(() => (name = Find(prefix)) != null && s_top.Stat(name + "/" + Kept, out _) == Status.Ok) && IsKept(name);
            volume = name;
            if (ok)
                Debug.Print(name + " came back after " + driver + " was killed");
            return ok;
        }

        private static bool ComesAndGoes(string volume, string other)
        {
            if (!Is(s_top.OpenFile(volume + "/" + Kept, ReadWrite, FileCreation.Never, out var file)))
                return false;
            Debug.Print("pull the disk out now");
            var ended = Status.Ok;
            var ok = Eventually(() => (ended = file.Length(out _)) != Status.Ok) && Is(ended, Status.DeviceRemoved);
            file.Close();
            ok = ok && Eventually(() => Find("nvme") == null) && IsKept(other);
            Debug.Print("plug the disk in now");
            return ok && Eventually(() => Find("nvme") != null) && IsKept(Find("nvme"));
        }

        // Where the volume on a disk of `driver` is that test-fs has.
        private static string Find(string driver)
        {
            for (ulong last = 0; s_admin.NextVolume(last, out last, out var path, out var format, out _, out _, out _, out _) == Status.Ok;)
            {
                if (format == "test-fs" && path.StartsWith(Volumes + driver))
                    return path;
            }

            return null;
        }

        private static bool Put(string path, string text)
        {
            if (!Is(s_top.OpenFile(path, FileRights.Write, FileCreation.IfMissing, out var file)))
                return false;
            var bytes = new byte[text.Length];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)text[i];
            var status = file.Write(bytes);
            file.Close();
            return Is(status);
        }

        private static string List(string path)
        {
            if (!Is(s_top.OpenDirectory(path, FileRights.Read, out var directory)))
                return "?";
            var text = string.Empty;
            ulong position = 0;
            while (directory.Next(ref position, out var entry) == Status.Ok)
                text += entry.Name + (entry.IsDirectory ? "/ " : " ");
            directory.Close();
            return text;
        }

        internal static byte[] Pattern(int length, int seed)
        {
            var bytes = new byte[length];
            for (var i = 0; i < length; i++)
                bytes[i] = (byte)(i * 7 + i / 251 + seed);
            return bytes;
        }

        internal static bool Same(byte[] a, byte[] b, int length)
        {
            for (var i = 0; i < length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }

            return true;
        }

        internal static bool Is(Status status, Status expected = Status.Ok, [CallerLineNumber] int line = 0) =>
            Check(status == expected, "line " + line + ": status " + ((ulong)status).ToString() + " instead of " + ((ulong)expected).ToString());

        internal static bool Eventually(Func<bool> condition)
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

        internal static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print(failure);
            return condition;
        }
    }
}

namespace System.Runtime.CompilerServices
{
    /// <summary>The compiler fills such a parameter in; the system's own library has no use for it.</summary>
    [AttributeUsage(AttributeTargets.Parameter)]
    internal sealed class CallerLineNumberAttribute : Attribute
    {
    }
}
