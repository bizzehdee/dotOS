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

        /// <summary>Which of what its manifest names the app may use now, without <see cref="AppPermissions.Listen"/>.</summary>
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

        /// <summary>Whether others may connect to this run of the app; <see cref="IPermissions.Ask"/> says with what. Only with <paramref name="mayAsk"/> the owner is asked.</summary>
        public Status Listening(string app, ulong run, AppManifest manifest, bool mayAsk) => _permissions == null ? Status.MissingRights
            : _permissions.Ask(app, run, AppPermissions.Listen, manifest.NetworkText, mayAsk ? NetworkQuestion.For(app, manifest) : string.Empty);

        /// <summary>The run has ended.</summary>
        public void End(ulong run) => _permissions?.EndRun(run);
    }
}
