#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.PermissionsSubsystem
{
    /// <summary>
    /// The decisions in Config (#213), for each app in a section <c>permission.&lt;app&gt;</c> that only this subsystem can get. What was decided about the network before there
    /// were permissions (#91), in <c>net.&lt;app&gt;</c>, is carried over once. Not thread-safe.
    /// </summary>
    internal sealed class DecisionFile
    {
        private const string OldKey = "access";
        private const string OldYes = "may listen: ";
        private const string OldNo = "may not listen: ";

        private static readonly string s_schema = Schema();

        private readonly IConfig _config;
        private readonly Notification _changed;
        private readonly Dictionary<string, AppSection> _sections = new Dictionary<string, AppSection>();
        private readonly Dictionary<string, string> _known = new Dictionary<string, string>();

        /// <param name="changed">Signalled when Config has read something from the disk, or something was set.</param>
        public DecisionFile(IConfig config, Notification changed)
        {
            _config = config;
            _changed = changed;
        }

        private delegate Status SectionCall(AppSection section, out string value);

        /// <summary>Whether what is on the disk is known by now.</summary>
        public bool IsLoaded(string app)
        {
            var isLoaded = false;
            Do(app, (AppSection section, out string value) =>
            {
                value = string.Empty;
                return section.Now.IsLoaded(out isLoaded);
            }, out _);
            return isLoaded;
        }

        public Status Read(string app, AppPermissions permission, out Decision decision)
        {
            decision = default;
            var key = PermissionList.NameAt(PermissionList.IndexOf(permission));
            var status = Do(app, (AppSection section, out string value) => section.Now.Get(key, out value), out var stored);
            if (status != Status.Ok)
                return status;
            // A Config that was started again may not have read the disk yet.
            if (stored.Length == 0 && _known.TryGetValue(app + "/" + key, out var known))
                stored = known;
            else
                _known[app + "/" + key] = stored;
            decision = Decision.Read(stored);
            return status;
        }

        public Status Write(string app, AppPermissions permission, Decision decision)
        {
            var key = PermissionList.NameAt(PermissionList.IndexOf(permission));
            var text = decision.Write();
            _known[app + "/" + key] = text;
            return Do(app, (AppSection section, out string value) =>
            {
                value = text;
                return section.Now.Set(key, text);
            }, out _);
        }

        // With the section made when it is needed, or anew when Config was started again.
        private Status Do(string app, SectionCall call, out string value)
        {
            value = string.Empty;
            for (var tries = 0; ; tries++)
            {
                var status = Status.Ok;
                if (!_sections.TryGetValue(app, out var section))
                {
                    status = Open(app, out section);
                    if (status != Status.Ok)
                        return status;
                    _sections[app] = section;
                }

                CarryOver(section);
                status = call(section, out value);
                if ((status != Status.PeerDied && status != Status.MissingRights) || tries != 0)
                    return status;
                _sections.Remove(app);
            }
        }

        private Status Open(string app, out AppSection section)
        {
            section = new AppSection();
            var status = _config.Section("permission." + app, s_schema, out var now);
            if (status != Status.Ok)
                return status;
            section.Now = new ConfigProxy(now);
            status = _config.Section("net." + app, "config." + OldKey + " = string", out var before);
            if (status != Status.Ok)
                return status;
            section.Before = new ConfigProxy(before);
            foreach (var each in new[] { section.Now, section.Before })
            {
                var signaller = _changed.ForSignalling(out status);
                if (status != Status.Ok)
                    continue;
                each.Watch(signaller);
                signaller.Close();
            }

            return Status.Ok;
        }

        // Once both are read from the disk. What was decided since then counts more.
        private static void CarryOver(AppSection section)
        {
            if (section.IsCarried || section.Now.IsLoaded(out var isNow) != Status.Ok || section.Before.IsLoaded(out var isBefore) != Status.Ok || !isNow || !isBefore
                || section.Before.Get(OldKey, out var old) != Status.Ok)
                return;
            section.IsCarried = true;
            if (old.Length == 0)
                return;
            if (old.StartsWith(OldYes))
                SetIfNew(section, AppPermissions.Listen, Decision.Allowed(old.Substring(OldYes.Length), 0));
            else if (old.StartsWith(OldNo))
                SetIfNew(section, AppPermissions.Listen, Decision.Refused(old.Substring(OldNo.Length)));
            else
            {
                // "blocked", and what nobody can have written.
                foreach (var each in new[] { AppPermissions.NetworkMachine, AppPermissions.NetworkLocal, AppPermissions.NetworkInternet })
                    SetIfNew(section, each, Decision.Refused(string.Empty));
            }

            section.Before.Set(OldKey, string.Empty);
        }

        private static void SetIfNew(AppSection section, AppPermissions permission, Decision decision)
        {
            var key = PermissionList.NameAt(PermissionList.IndexOf(permission));
            if (section.Now.Get(key, out var stored) == Status.Ok && stored.Length == 0)
                section.Now.Set(key, decision.Write());
        }

        private static string Schema()
        {
            var text = string.Empty;
            for (var i = 0; i < PermissionList.Count; i++)
                text += "config." + PermissionList.NameAt(i) + " = string\n";
            return text;
        }

        private sealed class AppSection
        {
            public IConfig Now { get; set; } = null!;

            public IConfig Before { get; set; } = null!;

            public bool IsCarried { get; set; }
        }
    }
}
