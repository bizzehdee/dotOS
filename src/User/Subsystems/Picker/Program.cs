#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PickerSubsystem
{
    /// <summary>
    /// The Picker subsystem (#186). Init gives it ApiNative with <see cref="INativeApi.PickerBadge"/>, where <see cref="NativeApi"/> looks for it, then the endpoint on which it
    /// serves <see cref="IPicker"/>, and FileSystem with <see cref="ServiceRoles.PickedFiles"/>.
    /// </summary>
    internal static class Program
    {
        private const int ServiceHandle = InitialHandles.FirstGrant + 4;
        private const int FilesHandle = InitialHandles.FirstGrant + 5;
        private const ulong LookNanoseconds = 1_000_000_000;
        private const ulong QuietLookNanoseconds = 100_000_000;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(ServiceHandle));
            var files = new Endpoint(InitialHandles.Get(FilesHandle));
            var changed = Notification.Create(out var status);
            if (!endpoint.IsValid || !files.IsValid || status != Status.Ok)
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            // What one that ended before this had opened: nobody would close it when its app ends.
            new FileSystemProxy(files).Close();
            var requests = new PickRequests(changed);
            if (Thread.Start(() => Serve(endpoint, requests)) == null)
                return 1;
            var root = new OpenedDirectory(files);
            var windows = new List<PickWindow>();
            Theme? theme = null;
            while (true)
            {
                var isQuiet = false;
                foreach (var each in windows)
                    isQuiet |= each.IsQuiet;
                changed.Wait(windows.Count == 0 ? 0 : isQuiet ? QuietLookNanoseconds : LookNanoseconds, out _);
                while (requests.Next() is { } request)
                {
                    status = theme == null ? LoadTheme(out theme) : Status.Ok;
                    PickWindow? window = null;
                    if (status == Status.Ok)
                        status = PickWindow.Open(request, requests, root, theme!, changed, () => Clock.MonotonicNanoseconds, out window);
                    if (window != null)
                        windows.Add(window);
                    else
                        requests.Answer(request, default, string.Empty);
                    Debug.Print(window != null ? "asks for " + request.AppName : "no window: " + ((ulong)status).ToString());
                }

                for (var i = windows.Count - 1; i >= 0; i--)
                {
                    if (!windows[i].Update())
                        windows.RemoveAt(i);
                }
            }
        }

        private static Status LoadTheme(out Theme? theme)
        {
            var status = SystemFonts.Load(out var sans, out var mono);
            theme = status == Status.Ok ? Theme.Light(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels)) : null;
            return status;
        }

        private static void Serve(Endpoint endpoint, PickRequests requests)
        {
            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new PickerDispatcher(requests));
            Debug.Print("stopped");
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
        }
    }
}
