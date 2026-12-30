using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.PermissionApp
{
    /// <summary>
    /// What an app can do while the owner changes it (#213). Without arguments it holds the terminal, a window and the network, and says each time that one is lost or there
    /// again, until its window is closed or two minutes are over. <c>listen</c> asks whether others may connect. <c>hold</c> takes the keyboard for a moment, and <c>peek</c>
    /// tries to reach the session of an app that does. <c>read</c> reads a line and says how long it was.
    /// <c>files</c> uses its own files and those that apps share, and says each time what it can do with them (#227), for two minutes.
    /// </summary>
    public static class Program
    {
        private const ulong Second = 1_000_000_000;
        private const ulong Patience = 120 * Second;
        private const int Slots = 8;
        private const int Generations = 200;

        public static int Main(string[] args)
        {
            var what = args.Length == 0 ? string.Empty : args[0];
            return what == "listen" ? Listen() : what == "hold" ? Hold() : what == "peek" ? Peek() : what == "read" ? Read() : what == "files" ? Files() : Watch();
        }

        private static int Watch()
        {
            var changed = Notification.Create(out _);
            Window window = null;
            NetworkAccess network = null;
            UdpSocket socket = null;
            var before = string.Empty;
            for (var until = Clock.MonotonicNanoseconds + Patience; Clock.MonotonicNanoseconds < until; Thread.Sleep(100))
            {
                var time = NativeApi.Time(out var clock);
                if (time == Status.Ok)
                    time = clock.Monotonic(out _);
                var console = NativeApi.Console(out var terminal);
                if (console == Status.Ok)
                    console = terminal.Write(string.Empty);
                // What it has, it goes on with. What it lost, it asks for again.
                var windows = window == null ? Status.PeerDied : window.Show();
                if (windows == Status.PeerDied)
                    windows = Window.Open("permissions", 60, 40, out window);
                var net = socket == null ? Status.PeerDied : socket.TryReceive(new byte[1], out _, out _, out _);
                if (net == Status.WouldBlock)
                    net = Status.Ok;
                if (net != Status.Ok)
                {
                    socket = null;
                    net = NativeApi.Network(out network);
                    if (net == Status.Ok)
                        net = network.OpenUdp(out socket);
                }

                var now = "time " + Text(time) + ", console " + Text(console) + ", windows " + Text(windows) + ", network " + Text(net);
                if (now != before)
                    Debug.Print(now);
                before = now;
            }

            return 0;
        }

        private static int Files()
        {
            OpenedDirectory own = null;
            OpenedDirectory shared = null;
            var before = string.Empty;
            for (var until = Clock.MonotonicNanoseconds + Patience; Clock.MonotonicNanoseconds < until; Thread.Sleep(100))
            {
                // What it has, it goes on with. What it lost, it asks for again.
                var ownFiles = own == null ? NativeApi.Data(out own) : Status.Ok;
                var sharedFiles = shared == null ? NativeApi.SharedData(FileRights.Read | FileRights.Write, out shared, out _) : Status.Ok;
                var now = "own " + Uses(ownFiles, ref own) + ", shared " + Uses(sharedFiles, ref shared);
                if (now.Contains("closed"))
                    continue;
                if (now != before)
                    Debug.Print(now);
                before = now;
            }

            return 0;
        }

        private static string Uses(Status status, ref OpenedDirectory directory)
        {
            if (status != Status.Ok)
                return Text(status);
            var listed = directory.Stat(string.Empty, out _);
            var written = directory.OpenFile("from-permission-app.txt", FileRights.Write, FileCreation.IfMissing, out var file);
            if (written == Status.Ok)
            {
                written = file.Write(new byte[] { (byte)'x' });
                file.Close();
            }

            if (listed == Status.PeerDied || written == Status.PeerDied)
            {
                directory = null;
                return "closed";
            }

            return "read " + Text(listed) + " write " + Text(written);
        }

        private static string Text(Status status) => status == Status.Ok ? "yes" : status == Status.MissingRights ? "not allowed" : ((ulong)status).ToString();

        private static int Listen()
        {
            if (NativeApi.Network(out var network) != Status.Ok)
                return 1;
            Debug.Print("asks to listen");
            var status = network.ListenTcp(7100, out var server);
            Debug.Print("listens: " + Text(status));
            if (status == Status.Ok)
                server.Close();
            return 0;
        }

        private static int Hold()
        {
            var ready = Notification.Create(out _);
            if (NativeApi.Console(out var console) != Status.Ok || console.Open(ready.ForSignalling(out _), out var session) != Status.Ok)
                return 1;
            Debug.Print("holds the keyboard");
            Thread.Sleep(3000);
            console.Close(session);
            Debug.Print("held the keyboard");
            return 0;
        }

        private static int Read()
        {
            var ready = Notification.Create(out _);
            if (NativeApi.Console(out var console) != Status.Ok || console.Open(ready.ForSignalling(out _), out var session) != Status.Ok)
                return 1;
            console.Write("say something: ");
            Debug.Print("waits for a line");
            if (ready.Wait(60 * Second, out _) != Status.Ok || console.Read(session, out var line) != Status.Ok)
                return 1;
            Debug.Print("read a line of " + line.Length.ToString());
            console.Close(session);
            return 0;
        }

        // The number of a session is a counter and a slot. It knows how they are made, and tries them all.
        private static int Peek()
        {
            if (NativeApi.Console(out var console) != Status.Ok)
                return 1;
            var reached = 0;
            for (var until = Clock.MonotonicNanoseconds + 10 * Second; Clock.MonotonicNanoseconds < until;)
            {
                for (ulong generation = 1; generation <= Generations; generation++)
                {
                    for (uint slot = 1; slot <= Slots; slot++)
                        reached += console.Read((generation << 16) | slot, out _) == Status.InvalidArgument ? 0 : 1;
                }
            }

            Debug.Print("reached " + reached.ToString() + " sessions of others");
            return 0;
        }
    }
}
