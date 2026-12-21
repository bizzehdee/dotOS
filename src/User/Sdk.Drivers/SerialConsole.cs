using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers
{
    /// <summary>
    /// A UART's side of Console (#55): serves <see cref="IConsoleDevice"/> on its own thread, writing each byte through
    /// the driver's <c>write</c> (a newline goes as CR LF), and attaches itself to Console. Shared by every UART driver.
    /// </summary>
    public sealed class SerialConsole : IConsoleDevice
    {
        private readonly Action<byte> _write;
        private Lock _lock;

        private SerialConsole(Action<byte> write) => _write = write;

        /// <summary>Serves a console device writing through <paramref name="write"/> and attaches it to Console.</summary>
        public static Status Attach(DeviceContext device, Action<byte> write)
        {
            var status = device.Console(out var console);
            if (status != Status.Ok)
                return status;
            var endpoint = Endpoint.Create(out status);
            if (status != Status.Ok)
                return status;
            var shared = endpoint.Duplicate(Rights.Send | Rights.Transfer, out status);
            if (status != Status.Ok)
                return status;
            var service = new SerialConsole(write);
            Thread.Start(() => IpcServer.Serve(endpoint, new ConsoleDeviceDispatcher(service)));
            return console.AttachDevice(shared);
        }

        public Status Write(string text)
        {
            if (text == null)
                return Status.InvalidArgument;
            _lock.Enter();
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\n')
                    _write((byte)'\r');
                _write(c < 0x80 ? (byte)c : (byte)'?');
            }

            _lock.Exit();
            return Status.Ok;
        }
    }
}
