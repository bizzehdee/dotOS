#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.ApiNative
{
    /// <summary>What the owner lets apps have (#213), as Permissions says. While that does not answer, an app gets none of it.</summary>
    internal sealed class AppGrants
    {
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

        /// <summary>With whom this run of the app may talk now (#223). False when Permissions did not answer about all of it.</summary>
        public bool TryReaches(string app, ulong run, AppManifest manifest, out AppAccess allowed)
        {
            allowed = AppAccess.None;
            var isKnown = true;
            for (var reach = AppAccess.Machine; reach <= AppAccess.Internet; reach = (AppAccess)((uint)reach << 1))
            {
                if ((manifest.Network & reach) == 0)
                    continue;
                var status = Reach(app, run, reach, mayAsk: false);
                if (status == Status.Ok)
                    allowed |= reach;
                isKnown &= status is Status.Ok or Status.NotFound or Status.MissingRights;
            }

            return isKnown;
        }

        /// <summary>
        /// Asks the owner about what is <paramref name="wanted"/>, in the manifest and not decided, one after the other. False while there is a question to be answered.
        /// </summary>
        public bool HasAsked(string app, ulong run, AppManifest manifest, AppAccess wanted)
        {
            for (var reach = AppAccess.Machine; reach <= AppAccess.Internet; reach = (AppAccess)((uint)reach << 1))
            {
                if ((manifest.Network & wanted & reach) != 0 && Reach(app, run, reach, mayAsk: true) == Status.WouldBlock)
                    return false;
            }

            return true;
        }

        /// <summary>Whether others may connect to this run of the app; <see cref="IPermissions.Ask"/> says with what. Only with <paramref name="mayAsk"/> the owner is asked.</summary>
        public Status Listening(string app, ulong run, AppManifest manifest, bool mayAsk) => _permissions == null ? Status.MissingRights
            : _permissions.Ask(app, run, AppPermissions.Listen, manifest.NetworkText, mayAsk ? NetworkQuestion.ForListening(app, manifest) : string.Empty);

        /// <summary>The run has ended.</summary>
        public void End(ulong run) => _permissions?.EndRun(run);

        private Status Reach(string app, ulong run, AppAccess reach, bool mayAsk)
        {
            var permission = (AppPermissions)((uint)reach << PermissionList.NetworkShift);
            return _permissions == null ? Status.MissingRights : _permissions.Ask(app, run, permission, string.Empty, mayAsk ? NetworkQuestion.ForReach(app, permission) : string.Empty);
        }
    }
}
