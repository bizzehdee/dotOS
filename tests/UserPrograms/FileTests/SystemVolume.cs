using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.FileTests
{
    /// <summary>
    /// The system volume at <c>/</c> (#77), beside a disk of the host's that has an EFI partition too, labelled DECOY. It runs four times in
    /// each of two boots from one disk: FileSystem, Storage and Device are killed in between. The host looks at both volumes afterwards.
    /// </summary>
    internal static class SystemVolume
    {
        private const string Kept = "/Home/kept between boots.txt";
        private const string Text = "written in the first boot";

        public static bool Run(OpenedDirectory top, FileSystemProxy admin, string part, ulong killedAt)
        {
            string decoy = null, system = null;
            // Those from before something was killed go on for a moment: only what was mounted after that has come back (#161).
            var ok = Program.Check(Program.Eventually(() => (system = Find(admin, "DOTKERNEL", killedAt)) != null && (decoy = Find(admin, "DECOY", killedAt)) != null
                && top.Stat("/Home", out _) == Status.Ok && top.Stat(decoy, out _) == Status.Ok), "the volumes were not mounted");
            var isFirst = ok && part == "1" && top.Stat(Kept, out _) == Status.NotFound;
            if (isFirst)
                ok = Program.Check(Put(top, Kept) && Put(top, decoy + "/data.txt") && Program.Is(top.MakeDirectory("/Data/other")) && Put(top, "/Data/other/secret.txt") && Program.Is(top.Flush()), "nothing could be written");
            ok = ok && Program.Check(Program.Eventually(() => IsKept(top, Kept) && IsKept(top, decoy + "/data.txt")),
                "what was written is not there");
            if (!ok)
                return false;

            ok = Program.Check(system == "/", "the system volume is at " + system)
                && Program.Check(decoy.AsSpan().StartsWith("/Volumes/".AsSpan()), "the other EFI partition is at " + decoy);
            foreach (var name in new[] { "System", "Apps", "Data", "Home" })
            {
                ok = ok && Program.Check(top.Stat("/" + name, out var entry) == Status.Ok && entry.IsDirectory, "there is no directory /" + name)
                    && Program.Check(top.Stat(decoy + "/" + name, out _) == Status.NotFound, "the other volume has " + name);
            }

            ok = ok && Program.Check(Has(top, "/", "Volumes") && Has(top, "/", "EFI") && Has(top, "/", "boot"), "/ lacks something")
                && Program.Check(top.Stat("/EFI/BOOT/limine.conf", out var config) == Status.Ok && config.Length != 0, "the boot files are not there");
            // What data-app wrote before this (#74): nothing yet, or a byte for each of its runs.
            ok = ok && Program.Check((top.Stat("/Data/data-app/runs.txt", out var runs) == Status.Ok) == !isFirst && (isFirst || runs.Length >= ulong.Parse(part) - 1),
                "data-app's file is not where it belongs");
            // Nobody flushes this one.
            if (isFirst)
                ok = ok && Program.Check(Put(top, "/Data/last.txt"), "/ takes nothing more");
            if (ok)
                Debug.Print("system " + part + ": everything was as it should be in the " + (isFirst ? "first" : "same or a later") + " boot");
            return ok;
        }

        // A volume's number is when it was mounted.
        private static string Find(FileSystemProxy admin, string wanted, ulong since)
        {
            for (ulong last = 0; admin.NextVolume(last, out last, out var path, out _, out var label, out _, out _, out _) == Status.Ok;)
            {
                if (label == wanted && last > since)
                    return path;
            }

            return null;
        }

        private static bool Has(OpenedDirectory top, string path, string name)
        {
            if (!Program.Is(top.OpenDirectory(path, FileRights.Read, out var directory)))
                return false;
            var has = false;
            ulong position = 0;
            while (!has && directory.Next(ref position, out var entry) == Status.Ok)
                has = entry.Name == name;
            directory.Close();
            return has;
        }

        private static bool Put(OpenedDirectory top, string path)
        {
            if (!Program.Is(top.OpenFile(path, FileRights.Write, FileCreation.Always, out var file)))
                return false;
            var ok = Program.Is(file.Write(Bytes()));
            file.Close();
            return ok;
        }

        private static bool IsKept(OpenedDirectory top, string path)
        {
            if (top.OpenFile(path, FileRights.Read, FileCreation.Never, out var file) != Status.Ok)
                return false;
            var bytes = new byte[100];
            var ok = file.Read(bytes, out var read) == Status.Ok && read == Text.Length && Program.Same(bytes, Bytes(), read);
            file.Close();
            return ok;
        }

        private static byte[] Bytes()
        {
            var bytes = new byte[Text.Length];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)Text[i];
            return bytes;
        }
    }
}
