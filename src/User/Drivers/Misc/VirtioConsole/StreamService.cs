using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.VirtioConsole
{
    /// <summary>Serves a port as an <see cref="IByteStream"/> (#61), with a thread that waits for, or polls for, received bytes.</summary>
    internal sealed class StreamService : IByteStream
    {
        private const ulong PollMilliseconds = 10;
        private const ulong InterruptMilliseconds = 1000;

        private readonly VirtioPciDevice _transport;
        private readonly VirtioConsolePort _port;
        private readonly Irq _irq;
        private Notification _ready;
        private ulong _bit;
        private Endpoint _endpoint;
        private volatile bool _stopped;
        private Lock _lock;

        public StreamService(ulong deviceId, string name, VirtioPciDevice transport, VirtioConsolePort port, Irq irq)
        {
            DeviceId = deviceId;
            LineName = name;
            _transport = transport;
            _port = port;
            _irq = irq;
        }

        public ulong DeviceId { get; }

        public string LineName { get; }

        public Status Name(out string name)
        {
            name = LineName;
            return Status.Ok;
        }

        public Status Serve(DeviceContext device)
        {
            _endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            if (Thread.Start(() => IpcServer.Serve(_endpoint, new ByteStreamDispatcher(this))) == null || Thread.Start(Receive) == null)
            {
                _stopped = true;
                _endpoint.Close();
                return Status.QuotaExceeded;
            }

            return device.Publish(_endpoint);
        }

        /// <summary>The device is going: no more access to it, once this returns, and with it still there, its queues are back.</summary>
        public void Stop(bool surprise)
        {
            _lock.Enter();
            var first = !_stopped;
            _stopped = true;
            if (first && !surprise)
                _transport.Reset();
            var ready = _ready;
            _ready = default;
            _lock.Exit();
            if (!first)
                return;
            _endpoint.Close();
            if (ready.IsValid)
                ready.Close();
        }

        public Status Write(ReadOnlySpan<byte> data)
        {
            if (data.Length > IByteStream.MaxBytes)
                return Status.InvalidArgument;
            _lock.Enter();
            var status = _stopped ? Status.DeviceRemoved : _port.Write(data);
            _lock.Exit();
            return status;
        }

        public Status Read(out byte[] data)
        {
            data = new byte[0];
            var buffer = new byte[IByteStream.MaxBytes];
            _lock.Enter();
            var length = 0;
            if (!_stopped)
            {
                _port.Service();
                length = _port.Read(buffer);
            }

            var gone = _stopped || _port.IsBroken;
            _lock.Exit();
            if (length == 0)
                return gone ? Status.DeviceRemoved : Status.WouldBlock;
            data = buffer.AsSpan(0, length).ToArray();
            return Status.Ok;
        }

        public Status Watch(Notification ready, ulong bit)
        {
            if (!ready.IsValid || bit == 0)
            {
                ready.Close();
                return Status.InvalidArgument;
            }

            _lock.Enter();
            var previous = _ready;
            var gone = _stopped;
            if (!gone)
            {
                _ready = ready;
                _bit = bit;
            }

            _lock.Exit();
            if (gone)
            {
                ready.Close();
                return Status.DeviceRemoved;
            }

            if (previous.IsValid)
                previous.Close();
            ready.Signal(bit);
            return Status.Ok;
        }

        // Tells the client that bytes came. Every wait ends within a second, so a lost interrupt costs only that.
        private void Receive()
        {
            while (!_stopped)
            {
                if (_irq == null)
                {
                    Thread.Sleep(PollMilliseconds);
                }
                else
                {
                    var status = _irq.Wait(InterruptMilliseconds);
                    if (status != Status.Ok && status != Status.TimedOut)
                        return;
                }

                _lock.Enter();
                if (!_stopped && _port.Service() && _ready.IsValid)
                    _ready.Signal(_bit);
                _lock.Exit();
            }
        }
    }
}
