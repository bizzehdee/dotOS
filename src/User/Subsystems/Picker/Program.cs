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

        private static readonly List<PickWindow> s_windows = new List<PickWindow>();
        private static PickRequests? s_requests;
        private static OpenedDirectory? s_root;
        private static Theme? s_theme;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(ServiceHandle));
            var files = new Endpoint(InitialHandles.Get(FilesHandle));
            if (!endpoint.IsValid || !files.IsValid || App.Watch(_ => Look()) is not { } asked)
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            // What one that ended before this had opened: nobody would close it when its app ends.
            new FileSystemProxy(files).Close();
            s_requests = new PickRequests(asked.Notification);
            s_root = new OpenedDirectory(files);
            if (Thread.Start(() => Serve(endpoint, s_requests)) == null)
                return 1;
            App.RunsWithoutWindows = true;
            return App.Run() == Status.Ok ? 0 : 1;
        }

        // Somebody asks, or somebody who asked has ended.
        private static void Look()
        {
            foreach (var window in s_windows.ToArray())
                window.CloseIfOver();
            while (s_requests!.Next() is { } request)
            {
                var status = s_theme == null ? LoadTheme(out s_theme) : Status.Ok;
                PickWindow? window = null;
                if (status == Status.Ok)
                    status = PickWindow.Open(request, s_requests, s_root!, s_theme!, out window);
                if (window != null)
                {
                    s_windows.Add(window);
                    window.Closed += () => s_windows.Remove(window);
                }
                else
                {
                    s_requests.Answer(request, default, string.Empty);
                }

                Debug.Print(window != null ? "asks for " + request.AppName : "no window: " + ((ulong)status).ToString());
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
