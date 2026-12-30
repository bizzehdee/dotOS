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
            var changed = Notification.Create(out var status);
            if (status != Status.Ok || NativeApi.Time(out var time) != Status.Ok)
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            // There is no screen before its driver runs.
            uint width = 0, height = 0;
            while (!TryBecomeDesktop(display, changed) || display.Size(out width, out height) != Status.Ok)
                Thread.Sleep(RetryMilliseconds);

            var starter = new NativeApiProxy(new Endpoint(InitialHandles.Get(NativeApi.ApiHandle)));
            status = SystemFonts.Load(out var sans, out var mono);
            var theme = status == Status.Ok ? Theme.Dark(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels)) : null;
            Shell shell = null;
            if (status == Status.Ok)
            {
                shell = new Shell(display, new Launching(starter, packages.IsValid ? new PackagesProxy(packages) : null, args), time, power.IsValid ? new PowerProxy(power) : null, theme, changed, programs);
                status = shell.Open((int)width, (int)height);
            }

            if (status != Status.Ok)
            {
                Debug.Print("no desktop: " + ((ulong)status).ToString());
                return 1;
            }

            Debug.Print("is there");
            while (true)
            {
                changed.Wait(Shell.LookNanoseconds, out var bits);
                status = shell.Update(bits);
                if (status is Status.Ok or Status.WouldBlock)
                    continue;
                // Display was started again, or has another screen. The windows come back by themselves, but it has to know whose they are.
                if (status != Status.PeerDied || !TryBecomeDesktop(display, changed))
                    Thread.Sleep(RetryMilliseconds);
                else if (display.Size(out var newWidth, out var newHeight) == Status.Ok && (newWidth != width || newHeight != height))
                    return 1;                               // Init starts it again, for that size
            }
        }

        private static bool TryBecomeDesktop(DisplayProxy display, Notification changed)
        {
            var signaller = changed.ForSignalling(out var status);
            if (status != Status.Ok)
                return false;
            status = display.AsDesktop(signaller);
            signaller.Close();
            return status == Status.Ok;
        }
    }
}
