#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.ShellSubsystem
{
    /// <summary>What apps may do, and the owner's word about it (#213). Tested on the host.</summary>
    internal sealed class PermissionCommands
    {
        private const string Usage = "usage: app permissions [<app>], or app allow, app deny or app forget with <app> <permission>";

        private readonly Action<string> _writeLine;

        /// <param name="writeLine">Shows a line.</param>
        public PermissionCommands(AppRights rights, Action<string> writeLine)
        {
            Rights = rights;
            _writeLine = writeLine;
        }

        public AppRights Rights { get; }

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

        private void ShowAll()
        {
            var count = 0;
            foreach (var name in Rights.Names())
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
            _writeLine("  " + PermissionList.Always + ": always   (" + PermissionList.AlwaysText + ")");
            for (var i = 0; i < PermissionList.Count; i++)
            {
                var permission = PermissionList.At(i);
                if ((declared & permission) != 0)
                    _writeLine("  " + PermissionList.NameAt(i) + ": " + Rights.StateText(app, permission, listening) + "   (" + PermissionList.TextAt(i) + ")");
            }
        }

        private void Decide(string app, string name, PermissionState state)
        {
            if (name == PermissionList.Always)
            {
                _writeLine("every app can " + PermissionList.AlwaysText + "; that cannot be changed");
                return;
            }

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

            var status = Rights.Decide(app, permission, listening, state);
            _writeLine(status == Status.Ok ? app + ": " + name + ": " + Rights.StateText(app, permission, listening)
                : "that could not be kept, and is forgotten when the system stops: status " + ((ulong)status).ToString());
        }

        private bool TryDeclared(string app, out AppPermissions declared, out string listening)
        {
            var status = Rights.Declared(app, out declared, out listening);
            if (status == Status.Ok)
                return true;
            _writeLine(status == Status.NotFound ? "there is no app " + app : app + ": its manifest cannot be read");
            return false;
        }
    }
}
