using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DesktopSubsystem
{
    /// <summary>Which apps there are, and starting them (#97).</summary>
    internal sealed class Launching
    {
        private const uint MaxListed = 256;

        private readonly INativeApi _api;
        private readonly IPackages _packages;               // null when there are none
        private readonly string[] _own;

        public Launching(INativeApi api, IPackages packages, string[] own)
        {
            _api = api;
            _packages = packages;
            _own = own;
        }

        /// <summary>By name. Those of the image, and those that the owner installed.</summary>
        public List<string> Apps()
        {
            var apps = new List<string>();
            foreach (var name in _own)
                Insert(apps, name);
            for (uint i = 0; _packages != null && i < MaxListed && _packages.At(i, out var name, out _, out _) == Status.Ok; i++)
                Insert(apps, name);
            return apps;
        }

        /// <summary>What to tell the person, or null when it runs.</summary>
        public string Start(string name)
        {
            var ended = Notification.Create(out var status);
            ulong app = 0;
            if (status == Status.Ok)
            {
                var signaller = ended.ForSignalling(out status);
                if (status == Status.Ok)
                {
                    status = _api.StartApp(name, string.Empty, signaller, out app);
                    signaller.Close();
                }

                // Somebody has to take how it ended, or ApiNative keeps that for ever.
                if (status == Status.Ok && Thread.Start(() => Watch(app, ended)) != null)
                    return null;
                if (status != Status.Ok)
                    ended.Close();
            }

            Debug.Print("could not start " + name + ": " + ((ulong)status).ToString());
            return status switch
            {
                Status.Ok => null,
                Status.NotFound => name + " is not there any more",
                Status.MissingRights => name + " may not run",
                Status.QuotaExceeded => "There is no room for " + name + ": close another app first",
                _ => name + " does not start (" + ((ulong)status).ToString() + ")",
            };
        }

        private void Watch(ulong app, Notification ended)
        {
            while (ended.Wait(out _) == Status.Ok && _api.AppExitStatus(app, out _) == Status.WouldBlock)
            {
            }

            ended.Close();
        }

        private static void Insert(List<string> names, string name)
        {
            var at = 0;
            while (at < names.Count && string.CompareOrdinal(names[at], name) < 0)
                at++;
            if (at == names.Count || names[at] != name)
                names.Insert(at, name);
        }
    }
}
