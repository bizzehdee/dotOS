using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DkApp
{
    public static class Program
    {
        /// <summary>Serves the greeting from a second thread, registers it with Name, then calls it as another app would.</summary>
        public static int Main(string[] args)
        {
            Debug.Print(Greeting.For(args));
            if (!NativeApi.IsAvailable)
                return 0;               // not started by the Native API subsystem: there is no Name to register with

            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return 1;
            var server = Thread.Start(() => IpcServer.Serve(endpoint, new GreeterDispatcher(new GreeterService())));
            if (server == null)
                return 1;               // no memory or thread left in the app's quota

            var service = endpoint.ForSending(0, out status);
            if (status == Status.Ok)
                status = GreeterService.Publish(service);
            var greeting = "";
            if (status == Status.Ok)
                status = GreeterService.Ask("through Name", out greeting);
            Debug.Print(status == Status.Ok ? greeting : "the greeter could not be used: " + ((ulong)status).ToString());

            Names.Unregister(GreeterService.ServiceName);
            endpoint.Close();
            server.Join();
            return status == Status.Ok ? 0 : 1;
        }
    }
}
