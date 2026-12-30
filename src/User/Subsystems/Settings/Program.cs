#nullable enable
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.SettingsSubsystem
{
    /// <summary>
    /// Settings (#99). Init gives it ApiNative with <see cref="INativeApi.SettingsBadge"/>, where <see cref="NativeApi"/> looks for it, Package only to list apps, Config with
    /// <see cref="LogBadges.OwnerSettings"/>, and Permissions as the owner. It is started when the person opens it, and ends when its window is closed.
    /// </summary>
    internal static class Program
    {
        private const int PackagesHandle = InitialHandles.FirstGrant + 4;
        private const int ConfigHandle = InitialHandles.FirstGrant + 5;
        private const int PermissionsHandle = InitialHandles.FirstGrant + 6;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var packages = new PackagesProxy(new Endpoint(InitialHandles.Get(PackagesHandle)));
            var rights = new AppRights(new PermissionsProxy(new Endpoint(InitialHandles.Get(PermissionsHandle))), new NativeApiProxy(new Endpoint(InitialHandles.Get(NativeApi.ApiHandle))),
                index => packages.At(index, out var name, out _, out _) == Status.Ok ? name : null);
            var status = SettingsWindow.Open(new ConfigProxy(new Endpoint(InitialHandles.Get(ConfigHandle))), rights, null, out var settings);
            if (settings == null)
            {
                Debug.Print("no window: " + ((ulong)status).ToString());
                return 1;
            }

            settings.Window.Update();
            Debug.Print("is open");
            return settings.Window.Run() == Status.Ok ? 0 : 1;
        }
    }
}
