using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.Init
{
    /// <summary>
    /// Init (M6 #30, M8 #48, #49): the first user process. It starts the Name and Native API subsystems from the initrd the
    /// kernel gave it, hands ApiNative a copy of the initrd, starts the sample app through ApiNative and waits for it,
    /// then stops ApiNative and Name and ends; the kernel's boot ends with it. With the argument <c>crash</c> (the
    /// <c>init-crash</c> test, #31) it dereferences null on purpose instead, which must end Init and leave the kernel
    /// running; with <c>name-tests</c> it also runs the Name subsystem's tests.
    /// </summary>
    internal static class Program
    {
        // Name badges: each component Init starts gets its own, below Name's minted range, which owns the names it registers
        // (#48). A delegator may ask Name for new identities (#49).
        private const ulong NameTestsBadgeA = 2;
        private const ulong NameTestsBadgeB = 3;
        private const ulong NameTestsDelegator = 4 | NameBadges.Delegator;
        private const ulong ApiNativeNameBadge = 5 | NameBadges.Delegator;

        // Name keeps a capability for each registered name: room for its limit of 256 and the calls in flight.
        private const ulong NameCapabilities = 512;

        // ApiNative carves each app's quota from its own (#49): room for a few 16 MiB apps.
        private const ulong ApiNativeMemoryBytes = 128UL * 1024 * 1024;
        private const ulong ApiNativeThreads = 64;
        private const ulong ApiNativeCapabilities = 512;
        private const ulong ApiNativeCpuWeight = 512;

        private const string SampleApp = "greeter-app";
        private const ulong AppEndedBit = 1;

        // What Name and ApiNative get on their own endpoints: Receive to serve, and Send, Duplicate and Transfer to badge
        // capabilities to themselves.
        private const Rights ServerRights = Rights.Receive | Rights.Send | Rights.Duplicate | Rights.Transfer;

        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static Holder s_nothing = null;

        private static int Main()
        {
            Debug.Print("hello from user mode");
            if (Arguments.Are("crash"))
            {
                Debug.Print("crashing on purpose");
                return s_nothing.Value;
            }

            var archive = ProgramArchive.Open(new MemoryObject(InitialHandles.Get(InitialHandles.FirstGrant)), out var opened);
            if (archive == null)
            {
                Debug.Print("the initrd could not be opened: " + Describe(opened));
                return 1;
            }

            var nameEndpoint = Endpoint.Create(out var created);
            var apiEndpoint = Endpoint.Create(out var createdApi);
            if (created != Status.Ok || createdApi != Status.Ok)
            {
                Debug.Print("no endpoints for name and api-native");
                return 1;
            }

            var nameOptions = new ProgramOptions { Capabilities = NameCapabilities };
            nameOptions.Grant(nameEndpoint, ServerRights);
            var name = Run(archive, "name", nameOptions);
            if (name == null)
                return 1;

            var ok = true;
            var api = StartApiNative(archive, apiEndpoint, nameEndpoint, out var apiNative);
            if (api != null)
            {
                ok &= RunApp(api, SampleApp);
                if (Arguments.Are("name-tests"))
                    ok &= RunNameTests(archive, nameEndpoint) & ApiNativeRefusesNonPrograms(api);
                ok &= Stop(apiEndpoint, apiNative);
            }
            else
            {
                ok = false;
            }

            ok &= Stop(nameEndpoint, name);
            return ok ? 0 : 1;
        }

        // ApiNative, with its own endpoint and a delegator's Name capability, then the programs it starts apps from: a copy
        // of the initrd, moved to it. Null when any step fails.
        private static NativeApiProxy StartApiNative(ProgramArchive archive, Endpoint apiEndpoint, Endpoint nameEndpoint, out ChildProcess apiNative)
        {
            apiNative = null;
            var delegator = nameEndpoint.ForSending(ApiNativeNameBadge, out var made);
            if (made != Status.Ok)
            {
                Debug.Print("no Name capability for api-native");
                return null;
            }

            var options = new ProgramOptions
            {
                MemoryBytes = ApiNativeMemoryBytes,
                Threads = ApiNativeThreads,
                Capabilities = ApiNativeCapabilities,
                CpuWeight = ApiNativeCpuWeight,
            };
            options.Grant(apiEndpoint, ServerRights);
            options.Grant(delegator, Rights.Send);
            apiNative = Run(archive, "api-native", options);
            delegator.Close();
            if (apiNative == null)
                return null;

            var api = new NativeApiProxy(apiEndpoint.ForSending(INativeApi.InitBadge, out made));
            var programs = archive.CopyArchive(out var copied);
            var status = made != Status.Ok ? made : copied != Status.Ok ? copied : api.UsePrograms(programs);
            if (status != Status.Ok)
            {
                Debug.Print("api-native has no programs: " + Describe(status));
                return null;
            }

            return api;
        }

        // An app through ApiNative: started, waited for, and its status reported; true when it exited with 0.
        private static bool RunApp(NativeApiProxy api, string app)
        {
            var ended = Notification.Create(out var created);
            if (created != Status.Ok)
                return false;
            var status = api.StartApp(app, string.Empty, ended, out var id);
            if (status != Status.Ok)
            {
                Debug.Print("api-native could not start " + app + ": " + Describe(status));
                ended.Close();
                return false;
            }

            Debug.Print("started " + app + " through api-native");
            ulong bits;
            do
            {
                status = ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & AppEndedBit) == 0);
            ended.Close();
            status = api.AppExitStatus(id, out var code);
            if (status != Status.Ok)
            {
                Debug.Print("no exit status for " + app + ": " + Describe(status));
                return false;
            }

            Debug.Print(app + " exited with status " + code);
            return code == 0;
        }

        // A test (#49): ApiNative starts only native programs, so a member that is not one, and a name the initrd does not
        // hold, are refused.
        private static bool ApiNativeRefusesNonPrograms(NativeApiProxy api)
        {
            var ok = true;
            ok &= Refuses(api, "init.sig", Status.InvalidArgument);
            ok &= Refuses(api, "no-such-app", Status.NotFound);
            if (ok)
                Debug.Print("api-native refused a member that is not a program and one that is missing");
            return ok;
        }

        private static bool Refuses(NativeApiProxy api, string member, Status expected)
        {
            var ended = Notification.Create(out var created);
            var status = created != Status.Ok ? created : api.StartApp(member, string.Empty, ended, out _);
            ended.Close();
            if (status == expected)
                return true;
            Debug.Print("api-native gave " + Describe(status) + " for " + member);
            return false;
        }

        // A service stops when its endpoint closes: every capability made from Init's goes, then Init's own.
        private static bool Stop(Endpoint endpoint, ChildProcess service)
        {
            endpoint.Revoke();
            endpoint.Close();
            return Ended(service);
        }

        private static bool RunNameTests(ProgramArchive archive, Endpoint nameEndpoint)
        {
            var a = nameEndpoint.ForSending(NameTestsBadgeA, out var madeA);
            var b = nameEndpoint.ForSending(NameTestsBadgeB, out var madeB);
            if (madeA != Status.Ok || madeB != Status.Ok)
            {
                Debug.Print("no Name capabilities for name-tests");
                return false;
            }

            var delegator = nameEndpoint.ForSending(NameTestsDelegator, out var madeDelegator);
            if (madeDelegator != Status.Ok)
            {
                Debug.Print("no delegator's Name capability for name-tests");
                return false;
            }

            var options = new ProgramOptions();
            options.Grant(a, Rights.Send);
            options.Grant(b, Rights.Send);
            options.Grant(delegator, Rights.Send);
            var tests = Run(archive, "name-tests", options);
            a.Close();
            b.Close();
            delegator.Close();
            return tests != null && Ended(tests);
        }

        // Starts a program, saying so; null when it could not be started.
        private static ChildProcess Run(ProgramArchive archive, string program, ProgramOptions options)
        {
            var status = archive.Start(program, options, out var child, out var reason);
            if (status != Status.Ok)
            {
                Debug.Print("could not start " + program + ": " + reason + " (" + Describe(status) + ")");
                return null;
            }

            Debug.Print("started " + program);
            return child;
        }

        // Waits for a child to end and says how; true when it exited with 0.
        private static bool Ended(ChildProcess child)
        {
            var status = child.Wait(out var code);
            if (status != Status.Ok)
            {
                Debug.Print("could not wait for " + child.Name + ": " + Describe(status));
                return false;
            }

            if (code == ChildProcess.KilledExitCode)
            {
                Debug.Print(child.Name + " was killed");
                return false;
            }

            Debug.Print(child.Name + " exited with status " + code);
            return code == 0;
        }

        private static string Describe(Status status) => ((ulong)status).ToString();

        private sealed class Holder
        {
            public int Value = 1;
        }
    }
}
