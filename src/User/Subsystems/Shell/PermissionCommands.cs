#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellSubsystem
{
    /// <summary>What apps may do, and the owner's word about it (#213). Tested on the host.</summary>
    internal sealed class PermissionCommands
    {
        private const uint MaxListed = 256;
        private const string Usage = "usage: app permissions [<app>], or app allow, app deny or app forget with <app> <permission>";

        private readonly IPermissions? _permissions;
        private readonly INativeApi? _apps;
        private readonly Func<uint, string?> _installed;
        private readonly Action<string> _writeLine;

        /// <param name="permissions">Null when the system has none.</param>
        /// <param name="installed">The name of the installed app at an index; null past the last.</param>
        public PermissionCommands(IPermissions? permissions, INativeApi? apps, Func<uint, string?> installed, Action<string> writeLine)
        {
            _permissions = permissions;
            _apps = apps;
            _installed = installed;
            _writeLine = writeLine;
        }

        /// <summary>What begins with <c>app</c>.</summary>
        public void Run(string[] words)
        {
            var command = words.Length > 1 ? words[1] : string.Empty;
            if (command == "permissions" && words.Length == 2)
                ShowAll();
            else if (command == "permissions" && words.Length == 3)
                Show(words[2]);
            else if (command is "allow" or "deny" or "forget" && words.Length == 4)
                Decide(words[2], words[3], command == "allow" ? PermissionState.Allowed : command == "deny" ? PermissionState.Refused : PermissionState.NotDecided);
            else
                _writeLine(Usage);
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

        /// <summary>One permission of an app as a person reads it.</summary>
        public string StateText(string app, AppPermissions permission, string listening)
        {
            var isAsked = (permission & PermissionList.Asked) != 0;
            if (_permissions == null || _permissions.StateOf(app, permission, isAsked ? listening : string.Empty, out var state) != Status.Ok)
                return "not known";
            return state switch
            {
                PermissionState.Refused => "no",
                PermissionState.Allowed => "yes",
                _ => isAsked ? "asks first" : "yes",
            };
        }

        /// <summary>Decides about several at once, for <c>net block</c>.</summary>
        public Status Decide(string app, AppPermissions permissions, PermissionState state)
        {
            if (_permissions == null)
                return Status.NotFound;
            var result = Status.Ok;
            for (var i = 0; i < PermissionList.Count; i++)
            {
                var status = (permissions & PermissionList.At(i)) == 0 ? Status.Ok : _permissions.Decide(app, PermissionList.At(i), string.Empty, state);
                if (status != Status.Ok)
                    result = status;
            }

            return result;
        }

        private static void Add(List<string> names, string name)
        {
            if (!names.Contains(name))
                names.Add(name);
        }

        private void ShowAll()
        {
            var count = 0;
            foreach (var name in Names())
            {
                count++;
                Show(name);
            }

            if (count == 0)
                _writeLine("no app runs or is installed");
        }

        private void Show(string app)
        {
            if (!TryDeclared(app, out var declared, out var listening))
                return;
            _writeLine(app + (declared == AppPermissions.None ? " asks for nothing" : string.Empty));
            for (var i = 0; i < PermissionList.Count; i++)
            {
                var permission = PermissionList.At(i);
                if ((declared & permission) != 0)
                    _writeLine("  " + PermissionList.NameAt(i) + ": " + StateText(app, permission, listening) + "   (" + PermissionList.TextAt(i) + ")");
            }
        }

        private void Decide(string app, string name, PermissionState state)
        {
            var index = PermissionList.IndexOf(name);
            if (index < 0)
            {
                _writeLine("there is no permission " + name + "; app permissions " + app + " lists those it asks for");
                return;
            }

            var permission = PermissionList.At(index);
            if (!TryDeclared(app, out var declared, out var listening))
                return;
            if (state == PermissionState.Allowed && (declared & permission) == 0)
            {
                _writeLine(app + " does not ask for that, so it cannot have it");
                return;
            }

            var status = _permissions == null ? Status.NotFound : _permissions.Decide(app, permission, (permission & PermissionList.Asked) != 0 ? listening : string.Empty, state);
            _writeLine(status == Status.Ok ? app + ": " + name + ": " + StateText(app, permission, listening)
                : "that could not be kept, and is forgotten when the system stops: status " + ((ulong)status).ToString());
        }

        private bool TryDeclared(string app, out AppPermissions declared, out string listening)
        {
            declared = AppPermissions.None;
            listening = string.Empty;
            var status = _apps == null ? Status.NotFound : _apps.DeclaredBy(app, out declared, out listening);
            if (status == Status.Ok)
                return true;
            _writeLine(status == Status.NotFound ? "there is no app " + app : app + ": its manifest cannot be read");
            return false;
        }
    }
}
