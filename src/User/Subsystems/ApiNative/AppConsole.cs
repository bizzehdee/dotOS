using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.ApiNative
{
    /// <summary>
    /// A console that apps can have: Console's, or a Terminal's (#99) for those that its shell starts. When that window is closed nobody may use this capability's number any
    /// more, which could be that of something else by then.
    /// </summary>
    internal sealed class AppConsole
    {
        private readonly Endpoint _endpoint;
        private bool _isOver;

        /// <param name="endpoint">With Duplicate and Revoke; this one's from now on.</param>
        public AppConsole(Endpoint endpoint) => _endpoint = endpoint;

        /// <summary>A copy for the app with this badge, by which the console tells it from others (#216). Under the lock, as the next.</summary>
        public Endpoint Lend(ulong app, out Status status)
        {
            status = Status.PeerDied;
            return _isOver ? default : _endpoint.ForLending(app, out status);
        }

        /// <summary>Closes it.</summary>
        public void End()
        {
            _isOver = true;
            _endpoint.Close();
        }

        /// <summary>For ApiNative itself, which closes it.</summary>
        public Endpoint LendOwn(out Status status)
        {
            status = Status.PeerDied;
            return _isOver ? default : _endpoint.ForSending(IConsole.ApiNativeBadge, out status);
        }
    }
}
