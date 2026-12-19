using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.NameTests
{
    /// <summary>A service for the tests to register and call (#48).</summary>
    [IpcInterface(Protocol = 0x7E58)]
    public interface IEcho
    {
        [IpcMethod(1)]
        Status Echo(string text, out string echoed);
    }

    /// <summary>
    /// The Name subsystem's tests (#48). Init starts this program with two Name capabilities, badged A (its first grant) and
    /// B (its second), and a delegator's (its third). It serves <see cref="IEcho"/> on an endpoint of its own from a second thread and checks:
    /// <list type="bullet">
    /// <item>a lookup of a name no one registered, and invalid names;</item>
    /// <item>A registers the endpoint, and B looks it up and calls it through the generated proxy;</item>
    /// <item>B cannot take or remove A's name;</item>
    /// <item>a full endpoint capability is kept narrowed to Send and Transfer;</item>
    /// <item>a capability that is not an endpoint is refused;</item>
    /// <item>only a delegator (the third grant) gets new identities, each with a badge of its own (#49);</item>
    /// <item>one badge's limit;</item>
    /// <item>A removes its name, after which it is gone.</item>
    /// </list>
    /// </summary>
    internal static class Program
    {
        private const string EchoName = "test.echo";

        private static int Main()
        {
            var a = new NameServiceProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            var b = new NameServiceProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var ok = Check(a.Lookup("test.nobody", out _) == Status.NotFound, "a name no one registered was found");
            ok &= RefusesInvalidNames(a);

            var echo = Endpoint.Create(out var created);
            ok &= Check(created == Status.Ok, "no endpoint for the echo service");
            var server = Thread.Start(() => IpcServer.Serve(echo, new EchoDispatcher(new EchoService())));

            var sending = echo.ForSending(0, out var made);
            ok &= Check(made == Status.Ok && a.Register(EchoName, sending) == Status.Ok, "A could not register a name");
            ok &= Check(b.Lookup(EchoName, out var found) == Status.Ok && Calls(found), "B could not call the service it looked up");
            ok &= Check(b.Register(EchoName, sending) == Status.AlreadyExists, "B took a name A owns");
            ok &= Check(b.Unregister(EchoName) == Status.MissingRights, "B removed a name A owns");

            // A replaces its entry with the full capability, which Name keeps as Send and Transfer only.
            ok &= Check(a.Register(EchoName, echo) == Status.Ok, "A could not replace its own entry");
            ok &= Check(b.Lookup(EchoName, out var narrowed) == Status.Ok && narrowed.GetRights(out var rights) == Status.Ok
                && rights == (Rights.Send | Rights.Transfer) && Calls(narrowed), "a full capability was not narrowed to Send and Transfer");

            ok &= RefusesANotification();
            ok &= MintsIdentitiesForDelegatorsOnly(a, sending);
            ok &= KeepsToTheBadgeLimit(a, sending);

            ok &= Check(a.Unregister(EchoName) == Status.Ok, "A could not remove its own name");
            ok &= Check(b.Lookup(EchoName, out _) == Status.NotFound, "a removed name was still found");

            // The echo server's receive ends once its only Receive capability closes.
            echo.Close();
            server.Join();
            if (ok)
                Debug.Print("name-tests: names were registered, looked up, called, guarded and removed");
            return ok ? 0 : 1;
        }

        private static bool RefusesInvalidNames(NameServiceProxy name)
        {
            var ok = true;
            string[] invalid = ["", "-test", "test.", ".test", "test..echo", "test echo", "tëst", "test.echo-", new string('a', 65)];
            foreach (var text in invalid)
                ok &= Check(name.Lookup(text, out _) == Status.InvalidArgument, "an invalid name was not refused");
            ok &= Check(name.Lookup(new string('a', 64), out _) == Status.NotFound, "a 64-character name was refused");
            return ok;
        }

        // #49: only a delegator (Init's third grant) gets new identities; a minted one owns its names and cannot mint.
        private static bool MintsIdentitiesForDelegatorsOnly(NameServiceProxy a, Endpoint service)
        {
            var delegator = new NameServiceProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var ok = Check(a.NewIdentity(out var refused) == Status.MissingRights && !refused.IsValid, "a plain badge minted an identity");
            ok &= Check(delegator.NewIdentity(out var identity) == Status.Ok && identity.GetRights(out var rights) == Status.Ok
                && rights == (Rights.Send | Rights.Transfer), "a delegator got no Send and Transfer identity");
            var minted = new NameServiceProxy(identity);
            ok &= Check(minted.Register("test.minted", service) == Status.Ok, "a minted identity could not register");
            ok &= Check(a.Register("test.minted", service) == Status.AlreadyExists, "another badge took a minted identity's name");
            ok &= Check(minted.NewIdentity(out _) == Status.MissingRights, "a minted identity minted another");
            ok &= Check(delegator.NewIdentity(out var second) == Status.Ok && second.Handle != identity.Handle
                && new NameServiceProxy(second).Unregister("test.minted") == Status.MissingRights, "two minted identities shared a badge");
            ok &= Check(minted.Unregister("test.minted") == Status.Ok, "a minted identity could not remove its name");
            identity.Close();
            second.Close();
            return ok;
        }

        // A notification in the endpoint's place: a raw Register call, since the proxy takes only an endpoint.
        private static bool RefusesANotification()
        {
            var notification = Notification.Create(out var created);
            var request = new IpcWriter();
            request.WriteString("test.notification");
            request.WriteNotification(notification);
            var status = IpcClient.Call(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)), IpcWire.Label(INameService.Protocol, 1), ref request, out var reply);
            notification.Close();
            return Check(created == Status.Ok && status == Status.Ok && (Status)reply.Label == Status.WrongType, "a notification was registered as a service");
        }

        private static bool KeepsToTheBadgeLimit(NameServiceProxy name, Endpoint service)
        {
            // EchoName counts as one of A's names already.
            var ok = true;
            for (var i = 1; i < 32; i++)
                ok &= Check(name.Register("test.limit" + i, service) == Status.Ok, "A could not register a name below its limit");
            ok &= Check(name.Register("test.limit32", service) == Status.QuotaExceeded, "A registered more names than its limit");
            for (var i = 1; i < 32; i++)
                ok &= Check(name.Unregister("test.limit" + i) == Status.Ok, "A could not remove a name");
            return ok;
        }

        private static bool Calls(Endpoint service) =>
            new EchoProxy(service).Echo("hello, name", out var echoed) == Status.Ok && echoed == "hello, name";

        private static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print("name-tests: " + failure);
            return condition;
        }

        private sealed class EchoService : IEcho
        {
            public Status Echo(string text, out string echoed)
            {
                echoed = text;
                return Status.Ok;
            }
        }
    }
}
