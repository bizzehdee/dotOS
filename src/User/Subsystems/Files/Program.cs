#nullable enable
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.FilesSubsystem
{
    /// <summary>
    /// Files (#99). Init gives it ApiNative with <see cref="INativeApi.FilesBadge"/>, where <see cref="NativeApi"/> looks for it, and FileSystem with
    /// <see cref="ServiceRoles.FileEditor"/>, with which it cannot change <c>/System</c> and <c>/Apps</c>. It is started when the person opens it, and ends when its window is
    /// closed and what was begun is done or stopped.
    /// </summary>
    internal static class Program
    {
        private const int FilesHandle = InitialHandles.FirstGrant + 4;
        private const ulong LookNanoseconds = 1_000_000_000;
        private const ulong ProgressNanoseconds = 200_000_000;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var files = new OpenedDirectory(new Endpoint(InitialHandles.Get(FilesHandle)));
            var changed = Notification.Create(out var status);
            Theme? theme = null;
            if (status == Status.Ok)
            {
                status = SystemFonts.Load(out var sans, out var mono);
                if (status == Status.Ok)
                    theme = Theme.Light(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels));
            }

            var background = new BackgroundWork(changed);
            var work = new FileWork(files);
            FilesWindow? window = null;
            if (status == Status.Ok)
                status = FilesWindow.Open(files, work, background.Start, theme, changed, out window);
            if (window == null)
            {
                Debug.Print("no window: " + ((ulong)status).ToString());
                return 1;
            }

            window.Update();                        // it is seen before anything is waited for
            Debug.Print("is open");
            while (!window.IsClosed || background.IsBusy)
            {
                changed.Wait(background.IsBusy ? ProgressNanoseconds : LookNanoseconds, out _);
                if (background.TryTake(out var result) && !window.IsClosed)
                    window.Finish(result);
                if (window.IsClosed)
                    continue;
                window.Update();
                if (!window.IsClosed)
                    continue;
                window.End();
                work.Stop();
            }

            CurrentProcess.Exit(0);
            return 0;
        }
    }
}
