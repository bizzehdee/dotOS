using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.PackageApp
{
    /// <summary>An installed app (#78): it prints its version, which only its manifest knows, its arguments, and how often it ran before.</summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var status = NativeApi.Config(out var settings);
            var version = string.Empty;
            if (status == Status.Ok)
                status = settings.Get("version", out version);
            OpenedDirectory own = null;
            if (status == Status.Ok)
                status = NativeApi.Data(out own);
            OpenedFile file = null;
            if (status == Status.Ok)
                status = own.OpenFile("runs.txt", FileRights.Read | FileRights.Write, FileCreation.IfMissing, out file);
            ulong runs = 0;
            if (status == Status.Ok)
                status = file.Length(out runs);
            if (status == Status.Ok)
                status = file.Append(new byte[] { (byte)'x' });
            if (status == Status.Ok)
                status = file.Flush();
            Debug.Print(status == Status.Ok ? "version " + version + " with '" + string.Join(" ", args) + "' after " + runs.ToString() + " runs" : "failed: " + ((ulong)status).ToString());
            return status == Status.Ok ? 0 : 1;
        }
    }
}
