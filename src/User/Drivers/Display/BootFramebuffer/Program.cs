using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.BootFramebuffer
{
    /// <summary>
    /// The framebuffer the boot loader left (#55; plan §10). Device makes its node from the kernel's copy of Limine's
    /// description, with the framebuffer's memory carved as Mmio 0 and the description as its firmware. The driver never
    /// calls firmware: it checks the description against the carved region, maps the region write-combining, and
    /// serves <see cref="IDisplayDevice"/> to each session. The Display subsystem (M14) will take the region over.
    /// </summary>
    [Driver("boot-framebuffer", Version = "0.1.0")]
    [MatchBus("boot-framebuffer")]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class BootFramebufferDriver : IDriver, IDisplayDevice
    {
        private FramebufferFormat _format;
        private FramebufferPainter _painter;
        private Lock _lock;

        private static int Main() => DriverHost.Run(new BootFramebufferDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            if (_painter != null)
                return Status.AlreadyExists;
            if (!device.TryDescribe(ResourceKind.Mmio, 0, out var regionBase, out var regionBytes))
                return Status.NotFound;
            var status = device.Firmware(out var description);
            if (status != Status.Ok)
                return status;
            if (!FramebufferFormat.TryParse(description, regionBase, regionBytes, out var format, out var problem) || format == null)
            {
                Debug.Print("boot-framebuffer: refused: " + problem);
                return Status.InvalidArgument;
            }

            status = device.MapRegisters(0, out var memory, writeCombining: true);
            if (status != Status.Ok)
                return status;
            _format = format;
            _painter = new FramebufferPainter(memory, format);
            var endpoint = Endpoint.Create(out status);
            if (status != Status.Ok)
                return status;
            Thread.Start(() => IpcServer.Serve(endpoint, new DisplayDeviceDispatcher(this)));
            status = device.Publish(endpoint);
            Debug.Print("boot-framebuffer: " + format.Width + "x" + format.Height + ", " + format.BitsPerPixel + " bits per pixel, pitch " + format.Pitch
                + (status == Status.Ok ? ", published" : ", not published"));
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        public Status Geometry(out uint width, out uint height, out uint pitch, out uint bitsPerPixel)
        {
            width = _format.Width;
            height = _format.Height;
            pitch = _format.Pitch;
            bitsPerPixel = _format.BitsPerPixel;
            return Status.Ok;
        }

        public Status Fill(uint x, uint y, uint width, uint height, uint rgb)
        {
            _lock.Enter();
            _painter.Fill(x, y, width, height, rgb);
            _lock.Exit();
            return Status.Ok;
        }

        public Status WriteRow(uint x, uint y, byte[] pixels)
        {
            if (pixels == null || pixels.Length % 3 != 0)
                return Status.InvalidArgument;
            _lock.Enter();
            _painter.WriteRow(x, y, pixels);
            _lock.Exit();
            return Status.Ok;
        }
    }
}
