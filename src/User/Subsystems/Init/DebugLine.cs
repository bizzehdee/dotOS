using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// The Debug subsystem (#61), which runs only on a machine that has the line for it (#196, the owner's choice): no other then has one more
    /// reader of what anybody may send. Process enforces who may be debugged.
    /// </summary>
    internal sealed class DebugLine
    {
        /// <summary>How long between two looks for the line, which may be plugged in later.</summary>
        public const ulong LookNanoseconds = 5_000_000_000;

        private readonly ProcessServiceProxy _process;
        private readonly Endpoint _processEndpoint;
        private readonly Endpoint _consoleEndpoint;
        private readonly Endpoint _deviceEndpoint;
        private readonly Endpoint _apiEndpoint;
        private readonly Endpoint _faults;
        private readonly DeviceManagerProxy _device;
        private bool _hasPrompt;
        private bool _failed;
        private ulong _nextLook;

        public DebugLine(ProcessServiceProxy process, Endpoint processEndpoint, Endpoint consoleEndpoint, Endpoint deviceEndpoint, Endpoint apiEndpoint)
        {
            _process = process;
            _processEndpoint = processEndpoint;
            _consoleEndpoint = consoleEndpoint;
            _deviceEndpoint = deviceEndpoint;
            _apiEndpoint = apiEndpoint;
            _faults = Endpoint.Create(out _);
            _device = new DeviceManagerProxy(deviceEndpoint.ForSending(Program.NoRoleBadge, out _));
        }

        /// <summary>Null until it was started.</summary>
        public Supervised Service { get; private set; }

        /// <summary>Starts Debug if the line is there. However often it is called, it looks only every <see cref="LookNanoseconds"/>.</summary>
        public void Look()
        {
            var now = Clock.MonotonicNanoseconds;
            if (Service != null || _failed || now < _nextLook)
                return;
            _nextLook = now + LookNanoseconds;
            if (!NamedStream.TryOpen(_device, ByteStreamNames.Debug, out var stream))
                return;
            stream.Close();
            _failed = !Start();
        }

        /// <summary>False, and said, when it cannot run.</summary>
        public bool Start()
        {
            _hasPrompt = _hasPrompt || _process.UsePrompt(_consoleEndpoint.ForSharing(ServiceRoles.Prompt, out _)) == Status.Ok;
            var run = _faults.IsValid && _hasPrompt ? Run() : null;
            if (run == null)
            {
                Debug.Print("debug: no port, or Process took no prompt, or it did not start");
                return false;
            }

            Service = Supervised.Watch("debug", _process, run, watched =>
            {
                EndItsApps();
                watched.Run = Run();
                return watched.Run != null;
            });
            return true;
        }

        /// <summary>As the machine stops.</summary>
        public void End()
        {
            if (Service == null)
                return;
            Service.End();
            EndItsApps();
        }

        /// <summary>For the tests: as above, but it is asked to end.</summary>
        public bool Stop() => Service.Stop(_faults);

        // One that a lost debugger had open may be stopped for ever.
        private void EndItsApps() => _process.EndAllOf(IProcessService.DebugBadge, out _);

        // Its fault port, whose end is its own, then Process and Device, neither with a role, and ApiNative, to start apps for a debugger.
        private ServiceRunInfo Run() => Program.StartServer(_process, "debug", _faults, _processEndpoint.ForSending(IProcessService.DebugBadge, out _),
            _deviceEndpoint.ForSending(Program.NoRoleBadge, out _), _apiEndpoint.ForSending(INativeApi.DebugBadge, out _));
    }
}
