using System;
using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Ipc;
using DotOS.Tests.Shared;
using DotOS.User.Runtime;

namespace DotOS.Tests.EduDriver
{
    /// <summary>
    /// edu-driver as Device runs it (#51): for each edu device, it turns memory decoding and bus mastering on, maps BAR0,
    /// checks the id register, and publishes an <see cref="IEduDevice"/> endpoint served on a thread of its own. Where the
    /// interrupt controller has MSIs, a thread waits on one of edu's, as a driver waits for its device (#57). Removing the
    /// device closes that endpoint; it logs whether the removal was a surprise, and how the interrupt wait ended.
    /// </summary>
    internal sealed class EduInstance : IDriver
    {
        private const int MaxDevices = 8;
        private const ulong IdRegister = 0x00;
        private const ulong LivenessRegister = 0x04;        // reads as the complement of what was written
        private const uint RefuseMark = 0x5EF05EED;
        private const ulong FactorialRegister = 0x08;
        private const int FactorialLooks = 1000;

        private static Lock s_lock;

        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static string s_nothing = null;

        private readonly ulong[] _ids = new ulong[MaxDevices];
        private readonly Endpoint[] _endpoints = new Endpoint[MaxDevices];
        private readonly EduService[] _services = new EduService[MaxDevices];

        public Status Start()
        {
            Debug.Print("started for Device");
            return Status.Ok;
        }

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            config.Enable(PciCommand.MemorySpace | PciCommand.BusMaster);
            status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            if ((registers.Read32(IdRegister) & 0xFF) != 0xED)
                return Status.InvalidArgument;
            if (registers.Read32(LivenessRegister) == ~RefuseMark)
            {
                registers.Write32(LivenessRegister, 0);
                Debug.Print("refusing the device once, as asked");
                return Status.InvalidArgument;
            }

            var endpoint = Endpoint.Create(out status);
            if (status != Status.Ok)
                return status;
            var service = new EduService(registers);
            if (Thread.Start(() => IpcServer.Serve(endpoint, new EduDeviceDispatcher(service))) == null)
            {
                Debug.Print("no thread to serve device " + device.Id);
                endpoint.Close();
                return Status.QuotaExceeded;
            }
            var id = device.Id;
            if (device.MessageInterrupt(out var irq) == Status.Ok)
            {
                Thread.Start(() =>
                {
                    Debug.Print("device " + id + " waits on its interrupt");
                    var waited = irq.Wait();
                    while (waited == Status.Ok)
                    {
                        irq.Acknowledge();
                        waited = irq.Wait();
                    }

                    Debug.Print("device " + id + "'s interrupt wait ended with " + (waited == Status.DeviceRemoved ? "DeviceRemoved" : ((ulong)waited).ToString()));
                    irq.Close();
                });
            }

            s_lock.Enter();
            for (var i = 0; i < MaxDevices; i++)
            {
                if (_ids[i] == 0)
                {
                    _ids[i] = device.Id;
                    _endpoints[i] = endpoint;
                    _services[i] = service;
                    break;
                }
            }

            s_lock.Exit();
            Debug.Print("drives device " + device.Id + " (" + device.MatchKey + ")");
            return device.Publish(endpoint);
        }

        // #57: the request in flight, if any, finishes first (EduService.Retire takes its lock), so nothing reads edu's
        // registers once this returns and Device revokes them; later requests get DeviceRemoved without touching edu.
        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            Endpoint endpoint = default;
            EduService service = null;
            s_lock.Enter();
            for (var i = 0; i < MaxDevices; i++)
            {
                if (_ids[i] == device.Id)
                {
                    endpoint = _endpoints[i];
                    service = _services[i];
                    _ids[i] = 0;
                    _services[i] = null;
                }
            }

            s_lock.Exit();
            service?.Retire();
            // The SDK has already shut it with DeviceRemoved (#57): closing, not revoking, leaves clients' sessions to say so.
            if (endpoint.IsValid)
                endpoint.Close();

            Debug.Print("removed device " + device.Id + (surprise ? " by surprise" : " in order"));
            return Status.Ok;
        }

        public Status Stop()
        {
            Debug.Print("stopping");
            return Status.Ok;
        }

        public Status Suspend() => Status.Ok;

        private sealed class EduService : IEduDevice
        {
            private readonly RegisterBlock _registers;
            private Lock _lock;
            private bool _removed;

            public EduService(RegisterBlock registers) => _registers = registers;

            /// <summary>The device is going: waits for a request touching it to finish; none touch it afterwards.</summary>
            public void Retire()
            {
                _lock.Enter();
                _removed = true;
                _lock.Exit();
            }

            public Status Factorial(uint n, out uint result)
            {
                result = 0;
                _lock.Enter();
                if (_removed)
                {
                    _lock.Exit();
                    return Status.DeviceRemoved;
                }

                // edu's status bit clears before the result is in: wait for a value other than n (.learnings).
                _registers.Write32(FactorialRegister, n);
                for (var i = 0; i < FactorialLooks && _registers.Read32(FactorialRegister) == n && n > 2; i++)
                    Thread.Sleep(1);
                result = _registers.Read32(FactorialRegister);
                _lock.Exit();
                return Status.Ok;
            }

            public Status Session(out ulong badge)
            {
                badge = IpcServer.CallerBadge;
                return Status.Ok;
            }

            public Status Crash()
            {
                Debug.Print("crashing on purpose");
                return (Status)s_nothing.Length;
            }

            public Status RefuseNext()
            {
                _lock.Enter();
                var status = _removed ? Status.DeviceRemoved : Status.Ok;
                if (status == Status.Ok)
                    _registers.Write32(LivenessRegister, RefuseMark);
                _lock.Exit();
                return status;
            }

            public Status CloseControl()
            {
                Debug.Print("closing its control endpoint");
                return new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)).Close();
            }
        }
    }
}
