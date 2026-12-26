using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.FileTests
{
    /// <summary>
    /// The FAT32 and initrd drivers in the guest (#76). The host made two volumes, labelled FIRST and SECOND, with files whose contents follow
    /// from their size, and afterwards has fsck.fat and mtools look at what is on them. Of the initrd it compares a checksum.
    /// </summary>
    internal static class Fat
    {
        private const FileRights ReadWrite = FileRights.Read | FileRights.Write;
        private const int Many = 120;
        private const string Folder = "/From DotKernel";

        private static OpenedDirectory s_top;
        private static FileSystemProxy s_admin;

        public static bool Run(OpenedDirectory top, FileSystemProxy admin, DeviceManagerProxy devices)
        {
            s_top = top;
            s_admin = admin;
            string first = null, second = null, initrd = null;
            if (!Program.Check(Program.Eventually(() => (first = Find("fat32", "FIRST")) != null && (second = Find("fat32", "SECOND")) != null && (initrd = Find("ustar", "")) != null),
                "the volumes were not mounted"))
                return false;
            var ok = Program.Check(ReadsInitrd(initrd), "the initrd is not as it should be");
            foreach (var volume in new[] { first, second })
                ok = ok && Program.Check(ReadsWhatIsThere(volume) && Changes(volume), volume + " does not work");
            ok = ok && Program.Check(SurvivesItsDriver(devices, first, second), "a volume did not come back with its driver");
            // Nobody flushes these: that is for the end.
            foreach (var volume in new[] { first, second })
                ok = ok && Program.Check(Put(volume + Folder + "/written last.bin", 70_000), volume + " takes nothing more");
            if (ok)
                Debug.Print("fat: everything was as it should be");
            return ok;
        }

        private static bool ReadsInitrd(string volume)
        {
            if (!Program.Is(s_top.OpenFile(volume + "/init", FileRights.Read, FileCreation.Never, out var file)) || !Program.Is(file.Length(out var length)))
                return false;
            var bytes = new byte[(int)length];
            var ok = Program.Is(file.Read(bytes, out var read)) && read == bytes.Length;
            file.Close();
            ulong hash = 14695981039346656037;
            foreach (var b in bytes)
                hash = (hash ^ b) * 1099511628211;
            Debug.Print("fat: init has " + length + " bytes and hash " + hash.ToString());
            return ok && Program.Is(s_top.Stat(volume + "/drivers/fat32/driver.elf", out var entry)) && entry.Length != 0
                && Program.Is(s_top.OpenFile(volume + "/new", ReadWrite, FileCreation.Always, out _), Status.MissingRights)
                && Program.Is(s_top.Remove(volume + "/init"), Status.MissingRights);
        }

        private static bool ReadsWhatIsThere(string volume)
        {
            var names = List(volume + "/From Linux");
            var ok = Program.Check(names.Count == 4, "there are " + names.Count + " files from Linux");
            foreach (var name in names)
                ok = ok && IsWhole(volume + "/from linux/" + name);         // whatever the case
            return ok;
        }

        private static bool Changes(string volume)
        {
            var folder = volume + Folder;
            var ok = Program.Is(s_top.MakeDirectory(folder)) && Program.Is(s_top.MakeDirectory(folder + "/many")) && Program.Is(s_top.MakeDirectory(folder + "/old"));
            for (var i = 0; ok && i < Many; i++)
                ok = Put(folder + "/many/one of many with number " + i + ".txt", i * 97 + 1);
            for (var i = 0; ok && i < Many; i += 2)
                ok = Program.Is(s_top.Remove(folder + "/many/one of many with number " + i + ".txt"));
            ok = ok && Program.Check(List(folder + "/many").Count == Many / 2, "not half of the many files are left") && Put(folder + "/a big one.bin", 700_000) && IsWhole(folder + "/a big one.bin");

            // Longer and shorter again, moved with the directory it is in, and what Linux wrote changed too.
            ok = ok && Put(folder + "/old/moved.bin", 40_000) && Program.Is(s_top.Rename(folder + "/old", folder + "/many/new")) && IsWhole(folder + "/many/new/moved.bin");
            ok = ok && Program.Is(s_top.Rename(folder + "/many/new", folder + "/many/new/inside"), Status.InvalidArgument);
            OpenedFile file = null;
            ok = ok && Program.Is(s_top.OpenFile(folder + "/many/new/moved.bin", ReadWrite, FileCreation.Never, out file));
            if (!ok)
                return false;
            var piece = new byte[1000];
            ok = Program.Is(file.SetLength(100_000)) && Program.Is(file.SetLength(20_000));
            file.Seek(30_000);
            ok = ok && Program.Is(file.Read(piece, out var read)) && Program.Check(read == 0, "something was read past the end") && Program.Is(file.SetLength(31_000));
            file.Seek(30_000);
            ok = ok && Program.Is(file.Read(piece, out read)) && Program.Check(read == 1000 && Program.Same(piece, new byte[1000], 1000), "what was added is not zeros") && Program.Is(file.SetLength(0));
            file.Seek(0);
            ok = ok && Program.Is(file.Write(Program.Pattern(31_000, 1)));
            // Removed while it is open.
            ok = ok && Program.Is(s_top.Remove(folder + "/many/new/moved.bin")) && Program.Is(file.Length(out var length)) && Program.Check(length == 31_000, "the removed file has " + length + " bytes");
            file.Close();
            ok = ok && Program.Is(s_top.Remove(volume + "/From Linux/removed.bin")) && Program.Is(s_top.Rename(volume + "/From Linux/renamed.bin", volume + Folder + "/was renamed.bin"));
            foreach (var name in new[] { "a:b", "what?", "ends." })
                ok = ok && Program.Is(s_top.OpenFile(folder + "/" + name, ReadWrite, FileCreation.Always, out _), Status.InvalidArgument);
            ok = ok && Program.Is(s_top.Stat(folder + "/many", out var entry)) && Program.Check(entry.IsDirectory && entry.Created > 0, "a directory is not one, or has no time");
            return ok && Program.Is(s_top.Flush());
        }

        // Each volume has a driver of its own, and one of them is killed: which one does not matter.
        private static bool SurvivesItsDriver(DeviceManagerProxy devices, string first, string second)
        {
            var volumes = new List<string>();
            for (ulong last = 0; s_admin.NextVolume(last, out last, out var path, out var format, out _, out _, out _, out _) == Status.Ok;)
            {
                if (format == "fat32")
                    volumes.Add(path);
            }

            var sessions = new List<OpenedDirectory>();
            foreach (var volume in volumes)
            {
                if (!Program.Is(s_top.OpenDirectory(volume, FileRights.Read, out var session)))
                    return false;
                sessions.Add(session);
            }

            var ended = 0;
            var ok = Program.Is(devices.Kill("fat32")) && Program.Eventually(() =>
            {
                ended = 0;
                foreach (var session in sessions)
                    ended += session.Stat("", out _) == Status.PeerDied ? 1 : 0;
                return ended != 0;
            });
            foreach (var session in sessions)
                session.Close();
            Debug.Print("fat: " + ended + " of " + sessions.Count + " volumes lost their driver");
            ok = ok && ended == 1 && Program.Eventually(() => s_top.Stat(first + Folder, out _) == Status.Ok && s_top.Stat(second + Folder, out _) == Status.Ok);
            return ok && IsWhole(first + Folder + "/a big one.bin") && IsWhole(second + Folder + "/a big one.bin");
        }

        private static string Find(string wantedFormat, string wantedLabel)
        {
            for (ulong last = 0; s_admin.NextVolume(last, out last, out var path, out var format, out var label, out _, out _, out _) == Status.Ok;)
            {
                if (format == wantedFormat && label == wantedLabel)
                    return path;
            }

            return null;
        }

        private static List<string> List(string path)
        {
            var names = new List<string>();
            if (!Program.Is(s_top.OpenDirectory(path, FileRights.Read, out var directory)))
                return names;
            ulong position = 0;
            while (directory.Next(ref position, out var entry) == Status.Ok)
                names.Add(entry.Name);
            directory.Close();
            return names;
        }

        private static bool Put(string path, int length)
        {
            if (!Program.Is(s_top.OpenFile(path, FileRights.Write, FileCreation.Always, out var file)))
                return false;
            var ok = Program.Is(file.Write(Program.Pattern(length, 1)));
            file.Close();
            return ok;
        }

        // Whether it has the bytes that its size asks for.
        private static bool IsWhole(string path)
        {
            if (!Program.Is(s_top.OpenFile(path, FileRights.Read, FileCreation.Never, out var file)) || !Program.Is(file.Length(out var length)))
                return false;
            var bytes = new byte[(int)length];
            var ok = Program.Is(file.Read(bytes, out var read)) && read == bytes.Length && Program.Same(bytes, Program.Pattern(bytes.Length, 1), bytes.Length);
            file.Close();
            return Program.Check(ok, path + " has something else in it");
        }
    }
}
