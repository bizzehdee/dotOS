using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Ipc;

namespace DkApp
{
    /// <summary>The greeting service: its implementation, and how other apps find and call it through Name.</summary>
    public sealed class GreeterService : IGreeter
    {
        public const string ServiceName = "example.greeter";

        /// <summary>Registers <paramref name="service"/>, which this app serves, so others can look it up.</summary>
        public static Status Publish(Endpoint service) => Names.Register(ServiceName, service);

        /// <summary>What any app does to use it: look the name up, then call through the generated proxy.</summary>
        public static Status Ask(string name, out string greeting)
        {
            greeting = "";
            var status = Names.Lookup(ServiceName, out var service);
            return status == Status.Ok ? new GreeterProxy(service).Greet(name, out greeting) : status;
        }

        public Status Greet(string name, out string greeting)
        {
            greeting = Greeting.For(name.Length == 0 ? new string[0] : new[] { name });
            return Status.Ok;
        }
    }
}
