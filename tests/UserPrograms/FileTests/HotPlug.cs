using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.ShellSubsystem;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.FileTests
{
    /// <summary>
    /// A disk with a FAT32 volume, PLUGGED, that comes and goes while files on it are in use (#72). The host plugs it in and pulls it out when a
    /// line ending in "now" says so, and looks at its files after each ejection.
    /// </summary>
    internal static class HotPlug
    {
        private const string Label = "PLUGGED";
        private const FileRights ReadWrite = FileRights.Read | FileRights.Write;

        // What the host looks for, with the bytes of Pattern.
        private const int Files = 12;
        private const int OpenBytes = 90_000;

        private static OpenedDirectory s_top;
        private static FileSystemProxy s_admin;
        private static DeviceManagerProxy s_devices;

        public static bool Run(OpenedDirectory top, FileSystemProxy admin, DeviceManagerProxy devices)
        {
            s_top = top;
            s_admin = admin;
            s_devices = devices;
            return LeavesInOrder() && StaysUnlessWritten() && IsPulledOut() && ComesBack();
        }

        // Nothing is flushed, and one file is still open.
        private static bool LeavesInOrder()
        {
            var volume = PlugIn();
            if (volume == null || !Program.Is(s_top.MakeDirectory(volume + "/kept")))
                return false;
            for (var i = 0; i < Files; i++)
            {
                if (!Put(volume + "/kept/file " + i + ".bin", i * 5000 + 1))
                    return false;
            }

            if (!Program.Is(s_top.OpenFile(volume + "/kept/open.bin", ReadWrite, FileCreation.Always, out var open)) || !Program.Is(open.Write(Program.Pattern(OpenBytes, 1)))
                || !Program.Is(Eject(volume)) || !Program.Check(IsGone(volume, open), "the ejected volume is still there"))
                return false;
            Debug.Print("it was ejected");
            return true;
        }

        // The host lets the first write of the root directory fail.
        private static bool StaysUnlessWritten()
        {
            var volume = PlugIn();
            if (volume == null || !Holds(volume) || !Program.Is(s_top.OpenFile(volume + "/refused.bin", ReadWrite, FileCreation.Always, out var open))
                || !Program.Is(open.Write(Program.Pattern(3000, 1))) || !Program.Is(Eject(volume), Status.WouldBlock))
                return false;
            // The same session goes on, which shows that nothing was unmounted; after a failure a flush has to go well first (IBlockDevice).
            if (!Program.Is(open.Flush()) || !Program.Is(open.SetLength(0)))
                return false;
            open.Seek(0);
            if (!Program.Is(open.Write(Program.Pattern(7000, 1))) || !Program.Is(Eject(volume)) || !Program.Check(IsGone(volume, open), "the volume did not go the second time"))
                return false;
            Debug.Print("it stayed once, and then it was ejected");
            return true;
        }

        private static bool IsPulledOut()
        {
            var volume = PlugIn();
            if (volume == null || !Holds(volume) || !Program.Is(s_top.OpenFile(volume + "/kept/open.bin", FileRights.Read, FileCreation.Never, out var open)))
                return false;
            Debug.Print("pull it out now");
            var data = Program.Pattern(60_000, 1);
            var status = Status.Ok;
            for (var i = 0; status == Status.Ok; i++)
            {
                status = s_top.OpenFile(volume + "/lost " + i % 20 + ".bin", FileRights.Write, FileCreation.Always, out var file);
                if (status != Status.Ok)
                    break;
                status = file.Write(data);
                file.Close();
            }

            if (!Program.Check(IsGone(volume, open), "the volume is still there without its disk"))
                return false;
            Debug.Print("it was pulled out");
            return true;
        }

        private static bool ComesBack()
        {
            var volume = PlugIn();
            if (volume == null || !Holds(volume) || !Put(volume + "/last.bin", 20_000) || !Program.Is(Eject(volume)))
                return false;
            Debug.Print("it came back and was ejected");
            return true;
        }

        private static string PlugIn()
        {
            Debug.Print("plug it in now");
            string volume = null;
            return Program.Check(Program.Eventually(() => (volume = Find()) != null), "the volume was not mounted") ? volume : null;
        }

        private static string Find()
        {
            for (ulong last = 0; s_admin.NextVolume(last, out last, out var path, out _, out var label, out _, out _, out _) == Status.Ok;)
            {
                if (label == Label)
                    return path;
            }

            return null;
        }

        // The volume is called after its disk: /Volumes/<disk>.p1.
        private static Status Eject(string volume)
        {
            var name = volume.Substring(volume.LastIndexOf('/') + 1);
            return Ejection.Run(s_devices, name.Substring(0, name.LastIndexOf('.')));
        }

        // It is listed no more, and a file that was open on it says why.
        private static bool IsGone(string volume, OpenedFile open)
        {
            var isGone = Program.Eventually(() => Find() == null && open.Length(out _) == Status.DeviceRemoved);
            open.Close();
            return isGone && Program.Is(s_top.Stat(volume + "/kept", out _), Status.NotFound);
        }

        private static bool Holds(string volume)
        {
            for (var i = 0; i < Files; i++)
            {
                if (!IsWhole(volume + "/kept/file " + i + ".bin", i * 5000 + 1))
                    return false;
            }

            return IsWhole(volume + "/kept/open.bin", OpenBytes);
        }

        private static bool Put(string path, int length)
        {
            if (!Program.Is(s_top.OpenFile(path, FileRights.Write, FileCreation.Always, out var file)))
                return false;
            var ok = Program.Is(file.Write(Program.Pattern(length, 1)));
            file.Close();
            return ok;
        }

        private static bool IsWhole(string path, int length)
        {
            if (!Program.Is(s_top.OpenFile(path, FileRights.Read, FileCreation.Never, out var file)))
                return false;
            var bytes = new byte[length + 1];
            var ok = Program.Is(file.Read(bytes, out var read)) && read == length && Program.Same(bytes, Program.Pattern(length, 1), length);
            file.Close();
            return Program.Check(ok, path + " has something else in it");
        }
    }
}
