using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Samples.GreeterApp
{
    /// <summary>A greeting service (protocol 0x0100, as the dk-library template's).</summary>
    [IpcInterface(Protocol = 0x0100)]
    public interface IGreeter
    {
        [IpcMethod(1)]
        Status Greet(string name, out string greeting);
    }

    /// <summary>
    /// The M8 exit sample (#49). Started by ApiNative, it serves <see cref="IGreeter"/> from a second thread, registers it
    /// with Name as <see cref="ServiceName"/>, looks it up, calls it through the generated proxy and prints the greeting;
    /// then it removes the name, stops its server and ends.
    /// </summary>
    internal static class Program
    {
        private const string ServiceName = "sample.greeter";

        private static int Main()
        {
            if (!NativeApi.IsAvailable || NativeApi.WhoAmI(out var me) != Status.Ok)
            {
                Debug.Print("greeter-app: not started by the Native API subsystem");
                return 1;
            }

            var endpoint = Endpoint.Create(out var created);
            if (created != Status.Ok)
                return Fail("no endpoint", created);
            var server = Thread.Start(() => IpcServer.Serve(endpoint, new GreeterDispatcher(new Greeter())));

            var sending = endpoint.ForSending(0, out var made);
            var status = made != Status.Ok ? made : Names.Register(ServiceName, sending);
            if (status != Status.Ok)
                return Fail("could not register " + ServiceName, status);
            status = Names.Lookup(ServiceName, out var found);
            if (status != Status.Ok)
                return Fail("could not look up " + ServiceName, status);
            status = new GreeterProxy(found).Greet(me, out var greeting);
            if (status != Status.Ok)
                return Fail("the call failed", status);
            Debug.Print("greeter-app: " + greeting);

            status = Names.Unregister(ServiceName);
            endpoint.Close();
            server.Join();
            return status == Status.Ok ? 0 : Fail("could not remove " + ServiceName, status);
        }

        private static int Fail(string what, Status status)
        {
            Debug.Print("greeter-app: " + what + " (" + ((ulong)status).ToString() + ")");
            return 1;
        }

        private sealed class Greeter : IGreeter
        {
            public Status Greet(string name, out string greeting)
            {
                greeting = "hello, " + name + ", from " + ServiceName + " through Name and a generated proxy";
                return Status.Ok;
            }
        }
    }
}
