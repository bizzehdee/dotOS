using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DesktopSubsystem
{
    /// <summary>
    /// The desktop (#97). Init gives it ApiNative with <see cref="INativeApi.DesktopBadge"/> and Time, where <see cref="NativeApi"/> looks for them, then Display with
    /// <see cref="ServiceRoles.Desktop"/>, Package with the same, which only lets it list the apps, and Power. Its arguments are the apps of the initrd that have windows.
    /// </summary>
    internal static class Program
    {
        private const int DisplayHandle = NativeApi.ConsoleHandle + 1;
        private const int PackagesHandle = DisplayHandle + 1;
        private const int PowerHandle = DisplayHandle + 2;
        private const int ProgramsHandle = InitialHandles.FirstGrant + 7;
        private const ulong RetryMilliseconds = 250;

        private static int Main(string[] args)
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var display = new DisplayProxy(new Endpoint(InitialHandles.Get(DisplayHandle)));
            var packages = new Endpoint(InitialHandles.Get(PackagesHandle));
            var power = new Endpoint(InitialHandles.Get(PowerHandle));
            var programs = new Notification(InitialHandles.Get(ProgramsHandle));
            if (NativeApi.Time(out var time) != Status.Ok)
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            // There is no screen before its driver runs.
            uint width = 0, height = 0;
            while (display.Size(out width, out height) != Status.Ok)
                Thread.Sleep(RetryMilliseconds);

            var starter = new NativeApiProxy(new Endpoint(InitialHandles.Get(NativeApi.ApiHandle)));
            var status = SystemFonts.Load(out var sans, out var mono);
            var theme = status == Status.Ok ? Theme.Dark(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels)) : null;
            if (status == Status.Ok)
            {
                var shell = new Shell(display, new Launching(starter, packages.IsValid ? new PackagesProxy(packages) : null, args), time, power.IsValid ? new PowerProxy(power) : null, theme, programs);
                status = shell.Open((int)width, (int)height);
            }

            if (status != Status.Ok)
            {
                Debug.Print("no desktop: " + ((ulong)status).ToString());
                return 1;
            }

            Debug.Print("is there");
            // It ends for a screen of another size, or when its windows are lost for good; Init starts it again then.
            App.Run();
            return 1;
        }
    }
}
