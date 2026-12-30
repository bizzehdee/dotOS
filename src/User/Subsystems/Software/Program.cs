#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.SoftwareSubsystem
{
    /// <summary>
    /// Software (#98). Init gives it ApiNative with <see cref="INativeApi.SoftwareBadge"/> and Time, where <see cref="NativeApi"/> looks for them, then Package as an
    /// administrator, the directory in which <c>fetch</c> leaves what it got, and the notification with which the desktop asks for the window. It stays when the window is
    /// closed, and waits for the next time.
    /// </summary>
    internal static class Program
    {
        private const int PackagesHandle = InitialHandles.FirstGrant + 4;
        private const int FilesHandle = InitialHandles.FirstGrant + 5;
        private const int ShowHandle = InitialHandles.FirstGrant + 6;
        private const string Fetcher = "fetch";
        private const string Fetched = "fetched";
        private const ulong DoneBit = 1 << 11;
        private const ulong LookNanoseconds = 1_000_000_000;

        private static Lock s_lock;
        private static string? s_result;                    // of what ran beside the window

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var api = new NativeApiProxy(new Endpoint(InitialHandles.Get(NativeApi.ApiHandle)));
            var packages = new PackagesProxy(new Endpoint(InitialHandles.Get(PackagesHandle)));
            var files = new OpenedDirectory(new Endpoint(InitialHandles.Get(FilesHandle)));
            var changed = new Notification(InitialHandles.Get(ShowHandle));
            if (!changed.IsValid || NativeApi.Time(out var time) != Status.Ok)
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            var said = new List<string>();
            FileOpener open = (string path, out Endpoint file) =>
            {
                var status = files.OpenFile(path, FileRights.Read, FileCreation.Never, out var opened);
                file = status == Status.Ok ? opened.Session : default;
                return status;
            };
            var repositories = new Repositories(packages, time, arguments => AppRunner.Run(api, Fetcher, arguments, said.Add), Fetched, open, file => new OpenedDirectory(file).Close(),
                path => files.Remove(path), said.Add);
            var catalogue = new Catalogue(packages, repositories, said);
            Action<Func<string>> start = work =>
            {
                if (Thread.Start(() => Finish(changed, work())) == null)
                    Finish(changed, "There is no memory for that now.");
            };

            SoftwareWindow? window = null;
            var isWorking = false;                          // perhaps still for a window that was closed meanwhile
            var isWanted = false;
            while (true)
            {
                changed.Wait(window == null ? 0 : LookNanoseconds, out var bits);
                isWanted |= (bits & SoftwareSignals.ShowBit) != 0;
                if (TakeResult() is { } result)
                {
                    isWorking = false;
                    window?.Finish(result);
                }

                if (window == null && isWanted && !isWorking)
                {
                    window = Open(catalogue, work =>
                    {
                        isWorking = true;
                        start(work);
                    }, changed);
                }

                // When it is there already, the desktop brings it to the front.
                isWanted &= window == null && isWorking;
                if (window == null)
                    continue;
                window.Update();
                if (!window.IsClosed)
                    continue;
                window.End();
                window = null;
            }
        }

        private static SoftwareWindow? Open(Catalogue catalogue, Action<Func<string>> start, Notification changed)
        {
            var status = SystemFonts.Load(out var sans, out var mono);
            SoftwareWindow? window = null;
            if (status == Status.Ok)
                status = SoftwareWindow.Open(catalogue, start, Theme.Light(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels)), changed, out window);
            Debug.Print(status == Status.Ok ? "is open" : "no window: " + ((ulong)status).ToString());
            return window;
        }

        private static void Finish(Notification changed, string result)
        {
            Debug.Print("says: " + result);
            s_lock.Enter();
            s_result = result;
            s_lock.Exit();
            changed.Signal(DoneBit);
        }

        private static string? TakeResult()
        {
            s_lock.Enter();
            var result = s_result;
            s_result = null;
            s_lock.Exit();
            return result;
        }
    }
}
