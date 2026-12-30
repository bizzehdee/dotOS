#nullable enable
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.TerminalSubsystem
{
    /// <summary>
    /// Terminal (#99): one window with a shell. Init gives it ApiNative with one of <see cref="INativeApi.TerminalBadge"/>, where <see cref="NativeApi"/> looks for it; the
    /// endpoint at which it is the shell's console; and a notification that says that the shell has ended. Init starts the shell, whose rights this program has none of, and ends
    /// it when this one ends. Another window is another process.
    /// </summary>
    internal static class Program
    {
        private const int ConsoleHandle = InitialHandles.FirstGrant + 4;
        private const int EndedHandle = InitialHandles.FirstGrant + 5;
        private const int Columns = 80;
        private const int Rows = 25;

        // So that it fits on the smallest screen, with its frame.
        private const int MostWidth = 760;
        private const int MostHeight = 480;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(ConsoleHandle));
            var ended = new Notification(InitialHandles.Get(EndedHandle));
            var status = SystemFonts.Load(out var sans, out var mono);
            GuiWindow? window = null;
            if (status == Status.Ok)
            {
                var theme = Theme.Dark(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels));
                var size = TerminalView.SizeOf(theme, Columns, Rows);
                status = GuiWindow.Open(string.Empty, System.Math.Min(size.Width, MostWidth), System.Math.Min(size.Height, MostHeight), out window, theme);
            }

            if (window == null)
            {
                Debug.Print("no window: " + ((ulong)status).ToString());
                return 1;
            }

            TerminalView? view = null;
            var console = new TerminalConsole(() => App.Post(() => view!.ShowNew()));
            view = new TerminalView(console, Columns, Rows);
            window.Content = view;
            window.Surface.Focus(view);
            window.Show();
            if (Thread.Start(() => IpcServer.Serve(endpoint, new ConsoleDispatcher(console))) == null || Thread.Start(() => Follow(ended, console)) == null)
            {
                Debug.Print("no threads");
                return 1;
            }

            Debug.Print("is open");
            // Its other threads wait for ever, so ending Main would not end the process.
            CurrentProcess.Exit(App.Run() == Status.Ok ? 0 : 1);
            return 1;
        }

        private static void Follow(Notification ended, TerminalConsole console)
        {
            if (ended.Wait(out var bits) != Status.Ok)
                return;
            if ((bits & SystemPrograms.ShellFailedBit) != 0)
                console.Write("\nThe shell has ended unexpectedly. Close this window and open another one.\n");
            else
                App.Post(App.Stop);
        }
    }
}
