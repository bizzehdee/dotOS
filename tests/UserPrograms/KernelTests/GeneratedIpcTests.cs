using System;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>The test service for generated IPC (#46): one method per kind of argument the generator carries.</summary>
    [IpcInterface(Protocol = 0x7E57)]
    public interface ITestService
    {
        [IpcMethod(1)]
        Status Scalars(int a, long b, uint c, ulong d, short e, ushort f, sbyte g, byte h, bool i, char j, Shade k, out long sum, out Shade echoed);

        [IpcMethod(2)]
        Status Texts(string text, byte[] bytes, ReadOnlySpan<byte> span, out string reversed, out byte[] doubled);

        [IpcMethod(3)]
        Status Ring(Notification notification, ulong bits);

        [IpcMethod(4)]
        Status Fail(ulong status);

        [IpcMethod(5)]
        Status Count(byte[] payload, out int length, out ulong badge);

        [IpcMethod(6)]
        Status Quit();

        [IpcMethod(7)]
        Status Capabilities(out ulong used);

        [IpcMethod(8)]
        Status Empty(out Notification none);

        [IpcMethod(9)]
        Status Bogus(out Endpoint bogus);

        [IpcMethod(10)]
        Status Make(out MemoryObject made);
    }

    public enum Shade : short
    {
        Dark = -2,
        Light = 7,
    }

    /// <summary>
    /// Generated IPC (#46) between two processes. <c>ipcgen-server</c> serves <see cref="ITestService"/> on the endpoint the
    /// kernel granted; <c>ipcgen-client</c> calls every method through the generated proxy, then asks the server to quit and
    /// finds the next call ends with PeerDied.
    /// </summary>
    internal static class GeneratedIpcTests
    {
        public static int Server()
        {
            var endpoint = new Endpoint(Kernel.InitialHandle(3));
            var status = IpcServer.Serve(endpoint, new TestServiceDispatcher(new TestService()));
            Debug.Print("ipcgen-server: serving ended");
            return status == Status.Ok ? 0 : 1;
        }

        public static int Client()
        {
            var service = new TestServiceProxy(new Endpoint(Kernel.InitialHandle(3)));
            var ok = Kernel.Check(
                service.Scalars(-5, long.MinValue, uint.MaxValue, ulong.MaxValue, short.MinValue, ushort.MaxValue, sbyte.MinValue, byte.MaxValue, true, 'Z', Shade.Dark, out var sum, out var echoed) == Status.Ok
                    && sum == unchecked(-5L + long.MinValue + uint.MaxValue + (long)ulong.MaxValue + short.MinValue + ushort.MaxValue + sbyte.MinValue + byte.MaxValue + 1 + 'Z' + (long)Shade.Dark)
                    && echoed == Shade.Dark,
                "ipcgen-client: scalars did not round-trip");

            var text = "héllo, wörld — odd length!";
            byte[] bytes = [1, 2, 3, 4, 5, 6, 7, 8, 9];
            ok &= Kernel.Check(service.Texts(text, bytes, new byte[] { 0xFF, 0x00, 0x7F }, out var reversed, out var doubled) == Status.Ok
                && reversed == Reverse(text) && doubled.Length == 9 + 3 && doubled[0] == 2 && doubled[8] == 18 && doubled[11] == 0xFE,
                "ipcgen-client: strings and bytes did not round-trip");
            ok &= Kernel.Check(service.Texts("", Array.Empty<byte>(), default, out var empty, out var none) == Status.Ok && empty == "" && none.Length == 0,
                "ipcgen-client: empty strings and bytes");

            var notification = Notification.Create(out var created);
            ok &= Kernel.Check(created == Status.Ok && service.Ring(notification, 0x5A) == Status.Ok
                && notification.Wait(out var bits) == Status.Ok && bits == 0x5A, "ipcgen-client: a notification passed through IPC was not signalled");

            ok &= Kernel.Check(service.Fail((ulong)Status.QuotaExceeded) == Status.QuotaExceeded, "ipcgen-client: a method's own status did not come back");

            var payload = new byte[1_000];
            for (var i = 0; i < payload.Length; i++)
                payload[i] = (byte)i;
            ok &= Kernel.Check(service.Count(payload, out var length, out var badge) == Status.Ok && length == 1_000 && badge == ClientBadge,
                "ipcgen-client: a 1,000-byte payload or the caller's badge did not arrive");
            ok &= Kernel.Check(service.Count(new byte[1_100], out _, out _) == Status.InvalidArgument, "ipcgen-client: a payload over the message limit was sent");

            var request = new IpcWriter();
            ok &= Kernel.Check(IpcClient.Call(new Endpoint(Kernel.InitialHandle(3)), IpcWire.Label(0x7E57, 99), ref request, out var unknown) == Status.Ok
                && (Status)unknown.Label == Status.NotImplemented, "ipcgen-client: an unknown method was not refused");
            request = new IpcWriter();
            ok &= Kernel.Check(IpcClient.Call(new Endpoint(Kernel.InitialHandle(3)), IpcWire.Label(0x1234, 1), ref request, out var foreign) == Status.Ok
                && (Status)foreign.Label == Status.NotImplemented, "ipcgen-client: an unknown protocol was not refused");
            request = new IpcWriter();
            request.WriteInt64(1);
            ok &= Kernel.Check(IpcClient.Call(new Endpoint(Kernel.InitialHandle(3)), IpcWire.Label(0x7E57, 1), ref request, out var malformed) == Status.Ok
                && (Status)malformed.Label == Status.InvalidArgument, "ipcgen-client: a short request reached the implementation");

            ok &= KeepsNoStrayCapabilities(service, notification);

            ok &= LeavesNoMemoryWithTheServer(service);

            // #124: an unset capability is an empty slot, and a reply the kernel refuses still answers the caller.
            ok &= Kernel.Check(service.Empty(out var unset) == Status.Ok && !unset.IsValid, "ipcgen-client: an empty capability did not come back empty");
            ok &= Kernel.Check(service.Bogus(out var bogus) == Status.InvalidHandle && !bogus.IsValid,
                "ipcgen-client: a reply the kernel refused did not come back as its status");

            ok &= Kernel.Check(service.Quit() == Status.PeerDied, "ipcgen-client: the call that ended the server did not end with PeerDied");
            ok &= Kernel.Check(service.Fail(0) == Status.PeerDied, "ipcgen-client: a call to the dead server did not end with PeerDied");
            if (ok)
                Debug.Print("ipcgen-client: every argument kind round-tripped, failures were reported, and a dead server gave PeerDied");
            return ok ? 0 : 1;
        }

        // #123: capabilities sent with a call that does not reach the implementation (another protocol, an unknown method,
        // a request that does not decode), and those beyond what a method reads, are closed by the server, not kept.
        private static bool KeepsNoStrayCapabilities(TestServiceProxy service, Notification notification)
        {
            var endpoint = new Endpoint(Kernel.InitialHandle(3));
            var ok = Kernel.Check(service.Capabilities(out var before) == Status.Ok, "ipcgen-client: the server's capability count could not be read");
            ok &= Kernel.Check(CallWithCapabilities(endpoint, IpcWire.Label(0x1234, 1), notification, 4, false, 0) == Status.NotImplemented,
                "ipcgen-client: capabilities on another protocol were not refused");
            ok &= Kernel.Check(CallWithCapabilities(endpoint, IpcWire.Label(0x7E57, 99), notification, 4, false, 0) == Status.NotImplemented,
                "ipcgen-client: capabilities on an unknown method were not refused");
            ok &= Kernel.Check(CallWithCapabilities(endpoint, IpcWire.Label(0x7E57, 3), notification, 2, false, 0) == Status.InvalidArgument,
                "ipcgen-client: a Ring without its bits reached the implementation");
            ok &= Kernel.Check(CallWithCapabilities(endpoint, IpcWire.Label(0x7E57, 3), notification, 3, true, 0x100) == Status.Ok
                && notification.Wait(out var bits) == Status.Ok && bits == 0x100, "ipcgen-client: a Ring with extra capabilities did not ring");
            ok &= Kernel.Check(service.Capabilities(out var after) == Status.Ok && after == before,
                "ipcgen-client: the server kept capabilities that never reached its implementation");
            return ok;
        }

        // #254: memory in a reply that the client has no room for stays with the server, which closes it.
        private static bool LeavesNoMemoryWithTheServer(TestServiceProxy service)
        {
            var ok = Kernel.Check(service.Make(out var made) == Status.Ok && made.Close() == Status.Ok, "ipcgen-client: memory did not arrive");
            ok &= Kernel.Check(service.Capabilities(out var before) == Status.Ok, "ipcgen-client: the server's capability count could not be read");
            // Each handle is linked to the one before, as an array would need room of its own.
            Held all = null;
            while (true)
            {
                var next = new Held { Before = all };
                next.Notification = Notification.Create(out var status);
                if (status != Status.Ok)
                    break;
                all = next;
            }

            var refused = 0;
            for (var i = 0; i < Refused; i++)
            {
                if (service.Make(out made) == Status.Ok && !made.IsValid)
                    refused++;
                else
                    made.Close();
            }

            for (; all != null; all = all.Before)
                all.Notification.Close();
            ok &= Kernel.Check(refused == Refused, "ipcgen-client: memory arrived where there was no room");
            var isKnown = service.Capabilities(out var after) == Status.Ok;
            return ok & Kernel.Check(isKnown && after <= before, "ipcgen-client: the server kept memory that did not arrive: " + before.ToString() + ", then " + after.ToString());
        }

        private const int Refused = 20;

        private sealed class Held
        {
            public Held Before { get; set; }

            public Notification Notification { get; set; }
        }

        // A raw call carrying `count` copies of the notification and, with `withWord`, one word.
        private static Status CallWithCapabilities(Endpoint endpoint, ulong label, Notification notification, int count, bool withWord, ulong word)
        {
            var request = new IpcWriter();
            for (var i = 0; i < count; i++)
                request.WriteNotification(notification);
            if (withWord)
                request.WriteUInt64(word);
            var status = IpcClient.Call(endpoint, label, ref request, out var reply);
            return status != Status.Ok ? status : (Status)reply.Label;
        }

        private const ulong BogusHandle = 0x7777_0000;

        /// <summary>The badge the kernel scenario gives the client's capability.</summary>
        public const ulong ClientBadge = 0xC11E;

        private static string Reverse(string text)
        {
            var characters = text.ToCharArray();
            Array.Reverse(characters);
            return new string(characters);
        }

        private sealed class TestService : ITestService
        {
            public Status Scalars(int a, long b, uint c, ulong d, short e, ushort f, sbyte g, byte h, bool i, char j, Shade k, out long sum, out Shade echoed)
            {
                sum = unchecked(a + b + c + (long)d + e + f + g + h + (i ? 1 : 0) + j + (long)k);
                echoed = k;
                return Status.Ok;
            }

            public Status Texts(string text, byte[] bytes, ReadOnlySpan<byte> span, out string reversed, out byte[] doubled)
            {
                reversed = Reverse(text);
                doubled = new byte[bytes.Length + span.Length];
                for (var i = 0; i < bytes.Length; i++)
                    doubled[i] = (byte)(bytes[i] * 2);
                for (var i = 0; i < span.Length; i++)
                    doubled[bytes.Length + i] = (byte)(span[i] * 2);
                return Status.Ok;
            }

            public Status Ring(Notification notification, ulong bits)
            {
                var status = notification.Signal(bits);
                notification.Close();
                return status;
            }

            public Status Fail(ulong status) => (Status)status;

            public Status Count(byte[] payload, out int length, out ulong badge)
            {
                length = payload.Length;
                for (var i = 0; i < payload.Length; i++)
                {
                    if (payload[i] != (byte)i)
                        length = -1;
                }

                badge = IpcServer.CallerBadge;
                return Status.Ok;
            }

            public unsafe Status Capabilities(out ulong used)
            {
                QuotaInfo info = default;
                var status = Kernel.Call(SyscallNumber.QuotaGet, out _, 0, (ulong)&info);
                used = info.CapabilitiesUsed;
                return status;
            }

            public Status Empty(out Notification none)
            {
                none = default;
                return Status.Ok;
            }

            // A handle this process does not hold: the kernel refuses to send it.
            public Status Bogus(out Endpoint bogus)
            {
                bogus = new Endpoint(BogusHandle);
                return Status.Ok;
            }

            public Status Make(out MemoryObject made)
            {
                var pages = PageBuffer.Allocate(1, out var status);
                made = pages == null ? default : pages.Detach();
                return status;
            }

            public Status Quit()
            {
                Debug.Print("ipcgen-server: quitting");
                Syscalls.ProcessExit(0);
                return Status.Ok;
            }
        }
    }
}
