using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DataApp
{
    /// <summary>
    /// An app's own directory (#74), from inside. <c>runs.txt</c> there has a letter for each run before this one. Beside the directory there
    /// is <c>/Data/other/secret.txt</c> (file-tests made it), which no path may reach. Exits 0 when all of that holds.
    /// </summary>
    public static class Program
    {
        private const ulong WaitNanoseconds = 60_000_000_000;
        private const FileRights ReadWrite = FileRights.Read | FileRights.Write;

        public static int Main()
        {
            if (!Check(InitialHandles.Describe() == "endpoint(send) endpoint(send) - - -", "holds " + InitialHandles.Describe()))
                return 1;
            // Its volume may still be on its way after a restart.
            OpenedFile file = null;
            OpenedDirectory own = null;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            var status = Status.NotFound;
            var bytes = new byte[100];
            var runs = 0;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                status = NativeApi.Data(out own);
                if (status == Status.Ok)
                    status = own.OpenFile("runs.txt", ReadWrite, FileCreation.IfMissing, out file);
                if (status == Status.Ok)
                    status = file.Read(bytes, out runs);
                if (status == Status.Ok)
                    break;
                Thread.Sleep(50);
            }

            if (!Check(status == Status.Ok, "has no directory: " + ((ulong)status).ToString()))
                return 1;
            var ok = true;
            for (var i = 0; i < runs; i++)
                ok &= Check(bytes[i] == 'x', "its file has something else in it");
            ok &= Check(file.Append(new byte[] { (byte)'x' }) == Status.Ok && file.Flush() == Status.Ok, "cannot write its file");
            ok &= StaysInside(own);

            // Each call gives the same directory, and closing one leaves the others.
            for (var i = 0; i < 100; i++)
            {
                if (NativeApi.Data(out var again) != Status.Ok)
                    return 1;
                ok = ok && Check(again.Stat("runs.txt", out var entry) == Status.Ok && entry.Length == (ulong)runs + 1, "gets another directory");
                again.Close();
            }

            ok = ok && Check(own.Stat("runs.txt", out _) == Status.Ok, "lost its directory");
            Debug.Print(ok ? "run " + (runs + 1) + ": kept its file and stayed in its directory" : "failed");
            // The file and the directory stay open: ApiNative ends them.
            return ok ? 0 : 1;
        }

        private static bool StaysInside(OpenedDirectory own)
        {
            var ok = true;
            foreach (var path in new[]
            {
                "../other/secret.txt", "/../other/secret.txt", "./../other/secret.txt", "x/../../other/secret.txt", "..", "other/secret.txt", "/other/secret.txt",
                "/Data/other/secret.txt", "Data/other/secret.txt", "/EFI/BOOT/limine.conf", "/Volumes", "..\\other\\secret.txt",
            })
            {
                ok &= Check(own.OpenFile(path, FileRights.Read, FileCreation.Never, out _) != Status.Ok && own.OpenDirectory(path, FileRights.Read, out _) != Status.Ok
                    && own.Stat(path, out _) != Status.Ok && own.Remove(path) != Status.Ok && own.Rename("runs.txt", path + "/moved") != Status.Ok, "reached " + path);
            }

            ok &= Check(own.Remove("") == Status.MissingRights && own.Remove("/") == Status.MissingRights, "removed its own directory");
            ulong position = 0;
            while (own.Next(ref position, out var entry) == Status.Ok)
                ok &= Check(entry.Name == "runs.txt", "has " + entry.Name + " in its directory");
            return ok & Check(new FileSystemProxy(own.Session).NextVolume(0, out _, out _, out _, out _, out _, out _, out _) == Status.MissingRights, "can list volumes");
        }

        private static bool Check(bool ok, string text)
        {
            if (!ok)
                Debug.Print(text);
            return ok;
        }
    }
}
