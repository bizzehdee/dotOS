using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Api
{
    /// <summary>
    /// The Name subsystem through the app's own identity (#49): the names an app registers belong to it, and only it can
    /// replace or remove them. Names are flat and dotted (<see cref="ServiceName"/>).
    /// </summary>
    public static class Names
    {
        /// <summary>Registers <paramref name="service"/>, which needs Send and Transfer, under <paramref name="name"/>.</summary>
        public static Status Register(string name, Endpoint service) => Proxy.Register(name, service);

        /// <summary>The service registered under <paramref name="name"/>, or <see cref="Status.NotFound"/>.</summary>
        public static Status Lookup(string name, out Endpoint service) => Proxy.Lookup(name, out service);

        public static Status Unregister(string name) => Proxy.Unregister(name);

        private static NameServiceProxy Proxy => new NameServiceProxy(new Endpoint(InitialHandles.Get(NativeApi.NameHandle)));
    }
}
