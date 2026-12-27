using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DeploySubsystem
{
    /// <summary>
    /// The Deploy subsystem (#78, plan §16): takes packages from <c>dk deploy</c> on the first virtio console and passes them to Package, which asks the
    /// owner first and checks the signature. It reads what anybody may send, so it holds nothing else: Device without a role, and Package's
    /// deploying half.
    /// </summary>
    internal static class Program
    {
        private const string Stream = "virtio-console.0";
        private const ulong DataBit = 1;
        private const ulong LookNanoseconds = 200_000_000;
        private const ulong RetryMilliseconds = 2000;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var device = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            var target = new Target(new PackagesProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1))));
            var events = Notification.Create(out var status);
            if (status != Status.Ok)
                return 1;
            while (true)
                Serve(target, Open(device), events);
        }

        // There may be none, or not yet, or it comes back after its driver was restarted.
        private static ByteStreamProxy Open(DeviceManagerProxy device)
        {
            while (true)
            {
                if (device.OpenSession(Stream, out var session) == Status.Ok)
                    return new ByteStreamProxy(session);
                Thread.Sleep(RetryMilliseconds);
            }
        }

        private static void Serve(Target target, ByteStreamProxy stream, Notification events)
        {
            var isGone = false;
            var receiver = new DeployReceiver(target, line => isGone |= !Send(stream, line + "\n"));
            var signaller = events.ForSignalling(out var status);
            if (status != Status.Ok || stream.Watch(signaller, DataBit) != Status.Ok)
            {
                Thread.Sleep(RetryMilliseconds);
                return;
            }

            Debug.Print("listening on " + Stream);
            while (!isGone)
            {
                while (!isGone && (status = stream.Read(out var data)) == Status.Ok)
                    receiver.Feed(data, Clock.MonotonicNanoseconds);
                isGone |= status != Status.WouldBlock;
                receiver.Look(Clock.MonotonicNanoseconds);
                if (!isGone)
                    events.Wait(LookNanoseconds, out _);
            }

            Debug.Print("lost " + Stream);
        }

        private static bool Send(ByteStreamProxy stream, string text)
        {
            var bytes = new byte[text.Length < IByteStream.MaxBytes ? text.Length : IByteStream.MaxBytes];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)text[i];
            return stream.Write(bytes) == Status.Ok;
        }

        private sealed class Target : IDeployTarget
        {
            private readonly PackagesProxy _packages;

            public Target(PackagesProxy packages) => _packages = packages;

            public Status Begin(ulong length) => _packages.BeginDeploy(length);

            public Status Part(ReadOnlySpan<byte> data) => _packages.DeployPart(data);

            public Status End(out string name, out string version, out string problem) => _packages.EndDeploy(out name, out version, out problem);
        }
    }
}
