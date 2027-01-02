using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.VirtioConsole
{
    /// <summary>
    /// A virtio console (#61): publishes its port as an <see cref="IByteStream"/>, which the Debug subsystem speaks GDB's
    /// protocol on. It is not a Console device: what a host types on it reaches only the client that opened it.
    /// </summary>
    [Driver("virtio-console", Version = "0.1.0")]
    [MatchPci(0x1AF4, 0x1043)]
    [Provides(typeof(IByteStream))]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class VirtioConsoleDriver : IDriver
    {
        private const int MaxPorts = 4;
        private readonly StreamService[] _ports = new StreamService[MaxPorts];

        private static int Main() => DriverHost.Run(new VirtioConsoleDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var slot = Array.IndexOf(_ports, null);
            if (slot < 0)
                return Status.QuotaExceeded;
            var status = VirtioPciDevice.Open(device, out var transport);
            PortControl control = null;
            Func<int, DmaBuffer> allocate = bytes => device.AllocateDma(bytes, out var buffer) == Status.Ok ? buffer : null;
            if (status == Status.Ok)
                status = PortControl.Find(transport, allocate, out control);
            if (status != Status.Ok)
            {
                transport?.Reset();
                Debug.Print("device " + device.Id + (status == Status.NotFound ? " has no port" : " is no modern virtio device: " + ((ulong)status).ToString()));
                return status;
            }

            // An MSI where the platform has them; otherwise the service looks for bytes itself.
            var vector = VirtioPciDevice.NoVector;
            if (device.MessageInterrupt(out var irq) == Status.Ok)
            {
                if (transport.UseMsiX(irq.MsiAddress, irq.MsiData) == Status.Ok)
                {
                    vector = 0;
                }
                else
                {
                    irq.Close();
                    irq = null;
                }
            }

            status = VirtioConsolePort.Open(transport, allocate, vector, control, out var port);
            if (status != Status.Ok)
            {
                transport.Reset();
                return status;
            }

            var service = new StreamService(device.Id, control == null ? string.Empty : control.Name, transport, port, irq);
            status = service.Serve(device);
            if (status != Status.Ok)
            {
                transport.Reset();
                return status;
            }

            _ports[slot] = service;
            Debug.Print("device " + device.Id + (irq != null ? " serves a byte stream, with interrupts" : " serves a byte stream, polled")
                + (service.LineName.Length == 0 ? string.Empty : ": " + service.LineName));
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            for (var i = 0; i < MaxPorts; i++)
            {
                if (_ports[i] == null || _ports[i].DeviceId != device.Id)
                    continue;
                _ports[i].Stop(surprise);
                _ports[i] = null;
            }

            return Status.Ok;
        }

        public Status Stop()
        {
            // The device must have let go of its queues before their memory is freed with the process.
            for (var i = 0; i < MaxPorts; i++)
                _ports[i]?.Stop(false);
            return Status.Ok;
        }

        public Status Suspend() => Status.Ok;
    }
}
