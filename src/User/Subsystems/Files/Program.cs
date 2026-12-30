#nullable enable
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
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

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var files = new OpenedDirectory(new Endpoint(InitialHandles.Get(FilesHandle)));
            var status = FilesWindow.Open(files, new FileWork(files), null, out var window);
            if (window == null)
            {
                Debug.Print("no window: " + ((ulong)status).ToString());
                return 1;
            }

            window.Show();                          // it is seen before it says so
            Debug.Print("is open");
            App.Run();
            CurrentProcess.Exit(0);
            return 0;
        }
    }
}
