using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Api
{
    /// <summary>
    /// The app's view of the Native API subsystem (#49). An app ApiNative started holds two capabilities: its own endpoint
    /// to ApiNative (<see cref="ApiHandle"/>) and its Name identity (<see cref="NameHandle"/>).
    /// </summary>
    public static class NativeApi
    {
        /// <summary>The initial handle of the app's endpoint to ApiNative.</summary>
        public const int ApiHandle = InitialHandles.FirstGrant;

        /// <summary>The initial handle of the app's Name identity.</summary>
        public const int NameHandle = InitialHandles.FirstGrant + 1;

        /// <summary>Whether this process was started by ApiNative, so <see cref="WhoAmI"/> and <see cref="Names"/> work.</summary>
        public static bool IsAvailable => InitialHandles.Get(ApiHandle) != 0 && InitialHandles.Get(NameHandle) != 0;

        /// <summary>The program name ApiNative started this app as.</summary>
        public static Status WhoAmI(out string name) =>
            new NativeApiProxy(new Endpoint(InitialHandles.Get(ApiHandle))).WhoAmI(out name);
    }
}
