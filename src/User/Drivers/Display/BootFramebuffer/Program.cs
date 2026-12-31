using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.BootFramebuffer
{
    /// <summary>
    /// The framebuffer the boot loader left (#55; plan §10). Device makes its node from the kernel's copy of Limine's
    /// description, with the framebuffer's memory carved as Mmio 0 and the description as its firmware. The driver never
    /// calls firmware: it checks the description against the carved region, and serves <see cref="IDisplayDevice"/> to the
    /// Display subsystem, which gets the region itself (#94). It never maps it.
    /// </summary>
    [Driver("boot-framebuffer", Version = "0.2.0")]
    [MatchBus("boot-framebuffer")]
    [Provides(typeof(IDisplayDevice))]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class BootFramebufferDriver : IDriver, IResumableDriver, IDisplayDevice
    {
        private const ulong PageBytes = 4096;

        private FramebufferFormat _format;
        private Capability _region;

        private static int Main() => DriverHost.Run(new BootFramebufferDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            if (_format != null)
                return Status.AlreadyExists;
            if (!device.TryDescribe(ResourceKind.Mmio, 0, out var regionBase, out var regionBytes))
                return Status.NotFound;
            var status = device.Firmware(out var description);
            if (status != Status.Ok)
                return status;
            if (!FramebufferFormat.TryParse(description, regionBase, regionBytes, out var format, out var problem) || format == null)
            {
                Debug.Print("refused: " + problem);
                return Status.InvalidArgument;
            }

            status = device.TakeRegion(0, out _region);
            if (status != Status.Ok)
                return status;
            _format = format;
            var endpoint = Endpoint.Create(out status);
            if (status != Status.Ok)
                return status;
            Thread.Start(() => IpcServer.Serve(endpoint, new DisplayDeviceDispatcher(this)));
            status = device.Publish(endpoint);
            Debug.Print("" + format.Width + "x" + format.Height + ", " + format.BitsPerPixel + " bits per pixel, pitch " + format.Pitch
                + (status == Status.Ok ? ", published" : ", not published"));
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        // The memory is the screen's as before. Whether the screen shows it again is up to the firmware.
        public Status Resume() => Status.Ok;

        public Status Geometry(out uint width, out uint height, out uint pitch, out uint bitsPerPixel)
        {
            width = _format.Width;
            height = _format.Height;
            pitch = _format.Pitch;
            bitsPerPixel = _format.BitsPerPixel;
            return Status.Ok;
        }

        public Status Colours(out byte redSize, out byte redShift, out byte greenSize, out byte greenShift, out byte blueSize, out byte blueShift)
        {
            redSize = _format.RedSize;
            redShift = _format.RedShift;
            greenSize = _format.GreenSize;
            greenShift = _format.GreenShift;
            blueSize = _format.BlueSize;
            blueShift = _format.BlueShift;
            return Status.Ok;
        }

        // One thread serves this, so no two take it at once.
        public Status Take(out Capability region, out uint start)
        {
            region = default;
            start = (uint)(_format.Base % PageBytes);        // the region begins with a page
            var status = _region.Revoke();
            if (status == Status.Ok)
                region = _region.Duplicate(Rights.Read | Rights.Write | Rights.Transfer, out status);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(region.Handle);
            return status;
        }
    }
}
