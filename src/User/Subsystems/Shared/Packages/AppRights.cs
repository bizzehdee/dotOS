#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Subsystems
{
    /// <summary>What apps may do, and the owner's word about it (#213), for the shell and for Settings (#99). Tested on the host.</summary>
    internal sealed class AppRights
    {
        private const uint MaxListed = 256;

        private readonly IPermissions? _permissions;
        private readonly INativeApi? _apps;
        private readonly Func<uint, string?> _installed;

        /// <param name="permissions">Null when the system has none.</param>
        /// <param name="installed">The name of the installed app at an index; null past the last.</param>
        public AppRights(IPermissions? permissions, INativeApi? apps, Func<uint, string?> installed)
        {
            _permissions = permissions;
            _apps = apps;
            _installed = installed;
        }

        /// <summary>Those that run and those that are installed, each once.</summary>
        public List<string> Names()
        {
            var names = new List<string>();
            for (uint i = 0; _apps != null && i < MaxListed && _apps.RunningApp(i, out var name) == Status.Ok; i++)
                Add(names, name);
            for (uint i = 0; i < MaxListed && _installed(i) is { } name; i++)
                Add(names, name);
            return names;
        }

        /// <summary>What the app's manifest asks for, and the ports it would listen at.</summary>
        public Status Declared(string app, out AppPermissions declared, out string listening)
        {
            declared = AppPermissions.None;
            listening = string.Empty;
            return _apps == null ? Status.NotFound : _apps.DeclaredBy(app, out declared, out listening);
        }

        /// <summary>One permission of an app as a person reads it.</summary>
        public string StateText(string app, AppPermissions permission, string listening)
        {
            var isAsked = (permission & PermissionList.Asked) != 0;
            if (_permissions == null || _permissions.StateOf(app, permission, About(permission, listening), out var state) != Status.Ok)
                return "not known";
            return state switch
            {
                PermissionState.Refused => "no",
                PermissionState.Allowed => "yes",
                _ => isAsked ? "asks first" : "yes",
            };
        }

        /// <summary>The owner's word about each of these. As <see cref="IPermissions.Decide"/>, and the last status that is not Ok.</summary>
        /// <param name="listening">As <see cref="Declared"/> gave it; only for <see cref="AppPermissions.Listen"/>.</param>
        public Status Decide(string app, AppPermissions permissions, string listening, PermissionState state)
        {
            if (_permissions == null)
                return Status.NotFound;
            var result = Status.Ok;
            for (var i = 0; i < PermissionList.Count; i++)
            {
                var permission = PermissionList.At(i);
                var status = (permissions & permission) == 0 ? Status.Ok : _permissions.Decide(app, permission, About(permission, listening), state);
                if (status != Status.Ok)
                    result = status;
            }

            return result;
        }

        // An answer about listening is about those ports, and one about the rest about all of it.
        private static string About(AppPermissions permission, string listening) => permission == AppPermissions.Listen ? listening : string.Empty;

        private static void Add(List<string> names, string name)
        {
            if (!names.Contains(name))
                names.Add(name);
        }
    }
}
