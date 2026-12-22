using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DebugSubsystem
{
    /// <summary>
    /// The Debug subsystem (#61, plan §2, §16): GDB on the first virtio console, for apps only and in developer mode only,
    /// which Process grants after asking the owner. It holds three capabilities: an endpoint to receive faults on (whose end
    /// is also its own), Process and Device, neither with any role.
    /// </summary>
    internal static class Program
    {
        private const string Stream = "virtio-console.0";
        private const ulong DataBit = 1;
        private const ulong FaultBit = 2;
        private const ulong LookNanoseconds = 200_000_000;     // for the app's end, which nothing signals
        private const ulong RetryMilliseconds = 500;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var port = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var process = new ProcessServiceProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var device = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var events = Notification.Create(out var madeEvents);
            var answer = Notification.Create(out var madeAnswer);
            if (!port.IsValid || madeEvents != Status.Ok || madeAnswer != Status.Ok)
            {
                Debug.Print("no port for faults, or no notifications");
                return 1;
            }

            var target = new AppTarget(process, port, answer, () => events.Signal(FaultBit));
            if (Thread.Start(() => ReceiveFaults(target)) == null)
                return 1;
            while (true)
                Serve(target, Open(device), events);
        }

        // Its return means Init closed the port: the subsystem is to end.
        private static void ReceiveFaults(AppTarget target)
        {
            var status = target.ReceiveFaults();
            Debug.Print("stopped");
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
        }

        // The console may be reported later, or come back after its driver was restarted.
        private static ByteStreamProxy Open(DeviceManagerProxy device)
        {
            while (true)
            {
                if (device.OpenSession(Stream, out var session) == Status.Ok)
                    return new ByteStreamProxy(session);
                Thread.Sleep(RetryMilliseconds);
            }
        }

        private static void Serve(AppTarget target, ByteStreamProxy stream, Notification events)
        {
            var gone = false;
            var server = new GdbServer(target, RegisterLayout.For(Platform.Architecture), bytes => gone |= !Send(stream, bytes));
            var signaller = events.ForSignalling(out var made);
            if (made != Status.Ok || stream.Watch(signaller, DataBit) != Status.Ok)
            {
                Thread.Sleep(RetryMilliseconds);
                return;
            }

            Debug.Print("listening on " + Stream);
            while (!gone)
            {
                var status = Status.Ok;
                while (!gone && (status = stream.Read(out var data)) == Status.Ok)
                    server.Feed(data);
                gone |= status != Status.WouldBlock;
                if (target.TakeFault(out var thread, out var signal))
                    server.Faulted(thread, signal);
                if (server.IsAttached && target.HasEnded(out var code))
                    server.Ended(code, code == Processes.ChildProcess.KilledExitCode);
                if (!gone)
                    events.Wait(LookNanoseconds, out _);
            }

            // Nobody can reach the app's debugger any more, so it goes on.
            target.Detach();
            Debug.Print("lost " + Stream);
        }

        private static bool Send(ByteStreamProxy stream, byte[] bytes)
        {
            for (var at = 0; at < bytes.Length; at += IByteStream.MaxBytes)
            {
                var length = bytes.Length - at < IByteStream.MaxBytes ? bytes.Length - at : IByteStream.MaxBytes;
                if (stream.Write(bytes.AsSpan(at, length)) != Status.Ok)
                    return false;
            }

            return true;
        }
    }
}
