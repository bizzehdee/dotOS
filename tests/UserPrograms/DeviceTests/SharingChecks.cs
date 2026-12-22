using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DeviceTests
{
    /// <summary>
    /// Two devices on one driver instance, and two clients on one device (#150). The test on the host holds the far end of each
    /// virtio console and says when each step happens.
    /// - <c>sharing</c> (Device as an admin): virtio-console runs with two devices, and each reaches its own far end.
    /// - <c>first</c> and <c>second</c> (Device without a role; <c>second</c> also a notification): two processes with a session
    ///   each to one device, writing numbered lines at once, until the host has <c>first</c> close its session. Bytes that
    ///   arrive go to whichever client reads, so <c>second</c> reads only once Init says <c>first</c> has ended.
    /// </summary>
    internal static class SharingChecks
    {
        private const string Driver = "virtio-console";
        private const string Shared = Driver + ".0";
        private const uint MaxListed = 64;
        private const ulong WaitNanoseconds = 60_000_000_000;
        private const ulong LineMilliseconds = 5;

        public static int Devices(DeviceManagerProxy device)
        {
            // A device counts as the driver's from when it is bound, and gets its name when the driver publishes it.
            string[] names = null;
            if (!Program.Check(Program.Eventually(() => (names = Published(device)).Length == 2), "virtio-console never published two devices"))
                return 1;
            if (!Program.Check(Attached(device) == 2 && names[0] != names[1], "virtio-console does not have exactly two devices, with a name each"))
                return 1;

            var ok = true;
            for (var i = 0; i < 2; i++)
            {
                var stream = Open(device, names[i], out _);
                ok &= Program.Check(stream != null && Write(stream, "this is " + names[i]), names[i] + " took no bytes");
                ok &= Program.Check(stream != null && ReadLine(stream) == "hello " + names[i], names[i] + " did not give its own far end's answer");
            }

            if (ok)
                Debug.Print("one virtio-console serves two devices, each with its own far end");
            return ok ? 0 : 1;
        }

        public static int First(DeviceManagerProxy device)
        {
            var stream = Open(device, Shared, out var session);
            if (stream == null)
                return 1;
            var received = string.Empty;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            for (var number = 0; received != "first close\n"; number++)
            {
                if (!Program.Check(Clock.MonotonicNanoseconds < deadline && Write(stream, "first " + number.ToString()), "first: a write failed, or nobody said to close"))
                    return 1;
                if (stream.Read(out var bytes) == Status.Ok)
                    received += Text(bytes);
                Thread.Sleep(LineMilliseconds);
            }

            return Program.Check(session.Close() == Status.Ok, "first: its session did not close") ? 0 : 1;
        }

        public static int Second(DeviceManagerProxy device, Notification firstEnded)
        {
            var stream = Open(device, Shared, out _);
            if (stream == null)
                return 1;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            for (var number = 0; firstEnded.Poll(out _) != Status.Ok; number++)
            {
                if (!Program.Check(Clock.MonotonicNanoseconds < deadline && Write(stream, "second " + number.ToString()), "second: a write failed, or first never ended"))
                    return 1;
                Thread.Sleep(LineMilliseconds);
            }

            Debug.Print("second: first has closed its session");
            var ok = Program.Check(ReadLine(stream) == "second still there?", "second: its session gave no question")
                & Program.Check(Write(stream, "second is still there"), "second: its session took no answer");
            return ok ? 0 : 1;
        }

        // The names of the driver's published devices.
        private static string[] Published(DeviceManagerProxy device)
        {
            var names = new List<string>();
            for (uint i = 0; i < MaxListed && device.NodeAt(i, out _, out _, out _, out var driver, out var name) == Status.Ok; i++)
            {
                if (driver == Driver && name.Length != 0)
                    names.Add(name);
            }

            return names.ToArray();
        }

        private static uint Attached(DeviceManagerProxy device)
        {
            for (uint i = 0; i < MaxListed && device.List(i, out var driver, out _, out var running, out var devices) == Status.Ok; i++)
            {
                if (driver == Driver)
                    return running ? devices : 0;
            }

            return 0;
        }

        private static ByteStreamProxy Open(DeviceManagerProxy device, string name, out Endpoint session)
        {
            var opened = default(Endpoint);
            var ok = Program.Check(Program.Eventually(() => device.OpenSession(name, out opened) == Status.Ok), "no session to " + name);
            session = opened;
            return ok ? new ByteStreamProxy(opened) : null;
        }

        private static bool Write(ByteStreamProxy stream, string line)
        {
            var bytes = new byte[line.Length + 1];
            for (var i = 0; i < line.Length; i++)
                bytes[i] = (byte)line[i];
            bytes[line.Length] = (byte)'\n';
            return stream.Write(bytes) == Status.Ok;
        }

        private static string ReadLine(ByteStreamProxy stream)
        {
            var text = string.Empty;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline && (text.Length == 0 || text[text.Length - 1] != '\n'))
            {
                if (stream.Read(out var bytes) == Status.Ok)
                    text += Text(bytes);
                else
                    Thread.Sleep(LineMilliseconds);
            }

            return text.Length == 0 ? text : text.Substring(0, text.Length - 1);
        }

        private static string Text(byte[] bytes)
        {
            var text = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                text[i] = (char)bytes[i];
            return new string(text);
        }
    }
}
