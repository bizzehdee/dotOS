using DotKernel.Abi;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.Init
{
    /// <summary>
    /// Init (M6 #30, M8 #48): the first user process. It starts the Name subsystem from the initrd the kernel gave it, runs
    /// what its argument asks for, then stops Name and ends; the kernel's boot ends with it. With the argument
    /// <c>crash</c> (the <c>init-crash</c> test, #31) it dereferences null on purpose instead, which must end Init and leave
    /// the kernel running; with <c>name-tests</c> it runs the Name subsystem's tests between.
    /// </summary>
    internal static class Program
    {
        // Name badges: each component Init starts gets its own, which owns the names it registers (#48).
        private const ulong NameTestsBadgeA = 2;
        private const ulong NameTestsBadgeB = 3;

        // Name keeps a capability for each registered name: room for its limit of 256 and the calls in flight.
        private const ulong NameCapabilities = 512;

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
            if (created != Status.Ok)
            {
                Debug.Print("no endpoint for name: " + Describe(created));
                return 1;
            }

            var nameOptions = new ProgramOptions { Capabilities = NameCapabilities };
            nameOptions.Grant(nameEndpoint, Rights.Receive);
            var name = Run(archive, "name", nameOptions);
            if (name == null)
                return 1;

            var ok = true;
            if (Arguments.Are("name-tests"))
                ok &= RunNameTests(archive, nameEndpoint);

            // Name stops when its endpoint closes: every capability made from Init's goes, then Init's own.
            nameEndpoint.Revoke();
            nameEndpoint.Close();
            ok &= Ended(name);
            return ok ? 0 : 1;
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

            var options = new ProgramOptions();
            options.Grant(a, Rights.Send);
            options.Grant(b, Rights.Send);
            var tests = Run(archive, "name-tests", options);
            a.Close();
            b.Close();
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
