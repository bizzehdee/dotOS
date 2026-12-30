#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.ApiNative
{
    /// <summary>What the owner lets apps have (#213), as Permissions says. While that does not answer, an app gets none of it.</summary>
    internal sealed class AppGrants
    {
        // Those with a question that is always the same.
        private const AppPermissions Plain = PermissionList.Asked & ~AppPermissions.Listen;

        private IPermissions? _permissions;

        /// <summary>Permissions, also again when it was started anew. <paramref name="changed"/> is signalled when something may have been taken from an app.</summary>
        public Status Use(IPermissions permissions, Notification changed)
        {
            _permissions = permissions;
            var signaller = changed.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            status = permissions.Watch(signaller);
            signaller.Close();
            return status;
        }

        /// <summary>Which of what its manifest names the app may use now, without what is asked for (<see cref="PermissionList.Asked"/>).</summary>
        public AppPermissions Allowed(string app, AppManifest manifest) => TryAllowed(app, manifest, out var allowed) ? allowed : AppPermissions.None;

        /// <summary>
        /// As <see cref="Allowed"/>, for what an app has already: false when Permissions did not answer. It is being started again then, and says so afterwards; until that an
        /// app keeps what it has.
        /// </summary>
        public bool TryAllowed(string app, AppManifest manifest, out AppPermissions allowed)
        {
            allowed = AppPermissions.None;
            var declared = manifest.Permissions;
            return declared == AppPermissions.None || (_permissions != null && _permissions.Allowed(app, declared, out allowed) == Status.Ok);
        }

        /// <summary>As <see cref="Allowed"/>, and why it is not known when it is not.</summary>
        public Status Read(string app, AppManifest manifest, out AppPermissions allowed)
        {
            allowed = AppPermissions.None;
            return _permissions == null ? Status.NotFound : _permissions.Allowed(app, manifest.Permissions, out allowed);
        }

        /// <summary>
        /// Which of <paramref name="declared"/> this run of the app may use now (#223, #227): of what the owner is asked about, without
        /// <see cref="AppPermissions.Listen"/>. False when Permissions did not answer about all of it.
        /// </summary>
        public bool TryAsked(string app, ulong run, AppPermissions declared, out AppPermissions allowed)
        {
            allowed = AppPermissions.None;
            var isKnown = true;
            for (var i = 0; i < PermissionList.Count; i++)
            {
                var permission = PermissionList.At(i);
                if ((declared & permission & Plain) == 0)
                    continue;
                var status = Ask(app, run, permission, mayAsk: false);
                if (status == Status.Ok)
                    allowed |= permission;
                isKnown &= status is Status.Ok or Status.NotFound or Status.MissingRights;
            }

            return isKnown;
        }

        /// <summary>Asks the owner about each of <paramref name="wanted"/> that is not decided, one after the other. False while there is a question to be answered.</summary>
        public bool HasAsked(string app, ulong run, AppPermissions wanted)
        {
            for (var i = 0; i < PermissionList.Count; i++)
            {
                var permission = PermissionList.At(i);
                if ((wanted & permission & Plain) != 0 && Ask(app, run, permission, mayAsk: true) == Status.WouldBlock)
                    return false;
            }

            return true;
        }

        /// <summary>Whether others may connect to this run of the app; <see cref="IPermissions.Ask"/> says with what. Only with <paramref name="mayAsk"/> the owner is asked.</summary>
        public Status Listening(string app, ulong run, AppManifest manifest, bool mayAsk) => _permissions == null ? Status.MissingRights
            : _permissions.Ask(app, run, AppPermissions.Listen, manifest.NetworkText, mayAsk ? PermissionQuestion.ForListening(app, manifest) : string.Empty);

        /// <summary>The run has ended.</summary>
        public void End(ulong run) => _permissions?.EndRun(run);

        private Status Ask(string app, ulong run, AppPermissions permission, bool mayAsk) => _permissions == null ? Status.MissingRights
            : _permissions.Ask(app, run, permission, string.Empty, mayAsk ? PermissionQuestion.For(app, permission) : string.Empty);
    }
}
