using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.LogSubsystem
{
    /// <summary>
    /// The Log subsystem (#60, plan §14.3). Initial handles from Init: its endpoint (receive, send, duplicate, transfer), and a
    /// read-only copy of the hardware root, which lets it read the kernel's log ring and nothing more (it cannot carve),
    /// and FileSystem as its own directory (#78).
    /// </summary>
    internal static class Program
    {
        private const ulong KernelPollMilliseconds = 100;
        private const int KernelChunk = 4096;
        private const int MaxLine = 512;

        private static int Main()
        {
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("no endpoint to serve");
                return 1;
            }

            var service = new LogService(endpoint, new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var root = InitialHandles.Get(InitialHandles.FirstGrant + 1);
            if (root != 0)
                Thread.Start(() => FollowKernel(service, root));
            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new LogDispatcher(service));
            Debug.Print("stopped");
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        // The kernel's log ring, every 100 ms, a line at a time into the kernel stream.
        private static void FollowKernel(LogService service, ulong root)
        {
            var reader = new KernelLogReader(root);
            var buffer = new byte[KernelChunk];
            var line = new char[MaxLine];
            var length = 0;
            while (reader.Read(buffer, out var count) == Status.Ok)
            {
                for (var i = 0; i < count; i++)
                {
                    var value = buffer[i];
                    if (value == '\n' || length == MaxLine)
                    {
                        if (length > 0)
                            service.AddKernelLine(new string(line, 0, length));
                        length = 0;
                    }
                    else if (value != '\r')
                    {
                        line[length++] = (char)value;
                    }
                }

                if (count < KernelChunk)
                    Thread.Sleep(KernelPollMilliseconds);
            }
        }
    }
}
