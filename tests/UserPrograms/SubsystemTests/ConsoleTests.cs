using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.SubsystemTests
{
    /// <summary>
    /// Console (#56): a write goes through the debug log while no device is attached, then to an attached test device;
    /// keys typed through Input become a line for the foreground session, echoed to the device.
    /// </summary>
    internal static class ConsoleTests
    {
        private const ulong ReadyBit = 1;

        public static bool Run(ConsoleProxy console, InputProxy input)
        {
            var ok = Program.Check(console.Write("console-test: hello through the debug log") == Status.Ok, "Console refused a write");

            var device = new TestDevice();
            var endpoint = Endpoint.Create(out var created);
            ok &= Program.Check(created == Status.Ok, "no endpoint for the test device");
            Thread.Start(() => IpcServer.Serve(endpoint, new ConsoleDeviceDispatcher(device)));
            ok &= Program.Check(console.AttachDevice(endpoint.ForSending(1, out _)) == Status.Ok, "Console refused a device");
            console.Write("to the device");
            ok &= Program.Check(device.Text == "to the device", "the attached device did not get the write");

            var ready = Notification.Create(out _);
            ok &= Program.Check(console.Open(ready.ForSignalling(out _), out var session) == Status.Ok, "Console refused a session");
            ok &= Program.Check(console.Read(session, out _) == Status.WouldBlock, "a new session had a line");
            input.SetKeymap("us");
            foreach (var key in new[] { KeyCode.H, KeyCode.I, KeyCode.X, KeyCode.Backspace, KeyCode.Enter })
            {
                input.Key(key, true);
                input.Key(key, false);
            }

            ok &= Program.Check(Program.WaitFor(ready, ReadyBit), "no line reached the session");
            ok &= Program.Check(console.Read(session, out var line) == Status.Ok && line == "hi", "the typed line was not \"hi\"");
            ok &= Program.Check(device.Text.Contains("hix\b \b"), "typing was not echoed to the device");
            ok &= Program.Check(console.Close(session) == Status.Ok && console.Read(session, out _) == Status.InvalidArgument, "a session outlived Close");
            if (ok)
                Debug.Print("subsystem-tests: Console wrote through the debug log and a device, and read a typed line");
            return ok;
        }

        // Records everything Console writes to it, in order.
        private sealed class TestDevice : IConsoleDevice
        {
            private static Lock s_lock;
            private string _text = string.Empty;

            public string Text
            {
                get
                {
                    s_lock.Enter();
                    var text = _text;
                    s_lock.Exit();
                    return text;
                }
            }

            public Status Write(string text)
            {
                s_lock.Enter();
                _text += text;
                s_lock.Exit();
                return Status.Ok;
            }
        }
    }
}
