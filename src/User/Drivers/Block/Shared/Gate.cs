using DotOS.User.Runtime;

namespace DotOS.Drivers.Block
{
    /// <summary>A lock that several objects can share.</summary>
    internal sealed class Gate
    {
        private Lock _lock = new Lock();

        public void Enter() => _lock.Enter();

        public void Exit() => _lock.Exit();
    }
}
