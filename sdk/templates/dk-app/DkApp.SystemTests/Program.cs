using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DkApp.SystemTests
{
    /// <summary>What the host tests cannot show: the service with the real kernel's messages and the real Name service.</summary>
    public static class Program
    {
        public static int Main()
        {
            var tests = new TestRun();
            tests.Run("nobody is there before the greeter is", () =>
                TestRun.Check(GreeterService.Ask("a", out _) == Status.NotFound, "somebody answered"));
            tests.Run("a registered greeter answers", AGreeterAnswers);
            return tests.Finish();
        }

        private static void AGreeterAnswers()
        {
            var endpoint = Endpoint.Create(out var status);
            TestRun.Check(status == Status.Ok, "no endpoint");
            var server = Thread.Start(() => IpcServer.Serve(endpoint, new GreeterDispatcher(new GreeterService())));
            try
            {
                TestRun.Check(GreeterService.Publish(endpoint.ForSending(0, out _)) == Status.Ok, "it could not be registered");
                TestRun.Check(GreeterService.Ask("a", out var greeting) == Status.Ok, "it could not be asked");
                TestRun.Check(greeting == "hello, a", "it said '" + greeting + "'");
            }
            finally
            {
                DotOS.Api.Names.Unregister(GreeterService.ServiceName);
                endpoint.Close();
                server.Join();
            }
        }
    }
}
