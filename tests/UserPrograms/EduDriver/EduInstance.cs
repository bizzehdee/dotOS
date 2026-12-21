using System;
using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Ipc;
using DotKernel.Tests.Shared;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.EduDriver
{
    /// <summary>
    /// edu-driver as Device runs it (#51): for each edu device, it turns memory decoding and bus mastering on, maps BAR0,
    /// checks the id register, and publishes an <see cref="IEduDevice"/> endpoint served on a thread of its own. Removing
    /// the device closes that endpoint.
    /// </summary>
    internal sealed class EduInstance : IDriver
    {
        private const int MaxDevices = 8;
        private const ulong IdRegister = 0x00;
        private const ulong FactorialRegister = 0x08;
        private const int FactorialLooks = 1000;

        private static Lock s_lock;

        private readonly ulong[] _ids = new ulong[MaxDevices];
        private readonly Endpoint[] _endpoints = new Endpoint[MaxDevices];

        public Status Start()
        {
            Debug.Print("edu-driver: started for Device");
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

            var endpoint = Endpoint.Create(out status);
            if (status != Status.Ok)
                return status;
            Thread.Start(() => IpcServer.Serve(endpoint, new EduDeviceDispatcher(new EduService(registers))));
            s_lock.Enter();
            for (var i = 0; i < MaxDevices; i++)
            {
                if (_ids[i] == 0)
                {
                    _ids[i] = device.Id;
                    _endpoints[i] = endpoint;
                    break;
                }
            }

            s_lock.Exit();
            Debug.Print("edu-driver: drives device " + device.Id + " (" + device.MatchKey + ")");
            return device.Publish(endpoint);
        }

        public Status RemoveDevice(DeviceContext device)
        {
            Endpoint endpoint = default;
            s_lock.Enter();
            for (var i = 0; i < MaxDevices; i++)
            {
                if (_ids[i] == device.Id)
                {
                    endpoint = _endpoints[i];
                    _ids[i] = 0;
                }
            }

            s_lock.Exit();
            if (endpoint.IsValid)
            {
                endpoint.Revoke();
                endpoint.Close();
            }

            Debug.Print("edu-driver: removed device " + device.Id);
            return Status.Ok;
        }

        public Status Stop()
        {
            Debug.Print("edu-driver: stopping");
            return Status.Ok;
        }

        public Status Suspend() => Status.Ok;

        private sealed class EduService : IEduDevice
        {
            private readonly RegisterBlock _registers;

            public EduService(RegisterBlock registers) => _registers = registers;

            public Status Factorial(uint n, out uint result)
            {
                // edu's status bit clears before the result is in: wait for a value other than n (.learnings).
                _registers.Write32(FactorialRegister, n);
                for (var i = 0; i < FactorialLooks && _registers.Read32(FactorialRegister) == n && n > 2; i++)
                    Thread.Sleep(1);
                result = _registers.Read32(FactorialRegister);
                return Status.Ok;
            }

            public Status Session(out ulong badge)
            {
                badge = IpcServer.CallerBadge;
                return Status.Ok;
            }

            public Status Crash()
            {
                Debug.Print("edu-driver: crashing on purpose");
                throw new Exception();
            }
        }
    }
}
