using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>A class driver's side of its device (#82), against a bus that counts what it is asked.</summary>
[Collection(BlockCollection.Name)]
public sealed class UsbLinkTests
{
    /// <summary>A device that was given up in the middle of something must not get the next thing (#233).</summary>
    [Fact]
    public void NothingIsBegunAfterACancel()
    {
        var bus = new CountingBus();
        Assert.Equal(Status.Ok, UsbLink.Open(bus, () => 0, out var link));
        var live = PageBuffer.Live;
        link!.Cancel();
        bus.Calls.Clear();
        Assert.Equal(Status.DeviceRemoved, link.Move(2, new byte[31], default, 1000, null, out _));
        Assert.Equal(Status.DeviceRemoved, link.Begin(0x81, 8, default, out _));
        Assert.Equal(Status.DeviceRemoved, link.Send(0x21, 0xFF, 0, 0));
        Assert.Equal(Status.DeviceRemoved, link.Read(0xA1, 0xFE, 0, 0, 1, out _));
        Assert.Equal(Status.DeviceRemoved, link.ClearHalt(0x81));
        Assert.Equal(Status.DeviceRemoved, link.GiveUp(0x81));
        Assert.Equal(Status.DeviceRemoved, link.AskBus(usb => usb.DetachPort(1)));
        Assert.Empty(bus.Calls);
        Assert.Equal(live, PageBuffer.Live);
        link.Close();
    }

    private sealed class CountingBus : IUsbInterface
    {
        public List<string> Calls { get; } = [];

        public Status Open(Notification changed, ulong bits, out UsbSpeed speed, out uint depth, out uint descriptorBytes)
        {
            (speed, depth, descriptorBytes) = (default, 0, 0);
            return Status.Ok;
        }

        public Status ReadDescriptors(uint offset, out byte[] part) => throw new NotSupportedException();

        public Status Transfer(byte endpoint, uint bytes, MemoryObject buffer, out ulong transfer)
        {
            transfer = 1;
            return Note("transfer");
        }

        public Status Request(ulong setup, MemoryObject buffer, out ulong transfer)
        {
            transfer = 1;
            return Note("request");
        }

        public Status NextEnded(out ulong transfer, out Status result, out uint moved, out MemoryObject buffer)
        {
            (transfer, result, moved, buffer) = (0, Status.Ok, 0, default);
            return Status.WouldBlock;
        }

        public Status GiveUp(byte endpoint) => Note("give up");

        public Status ClearHalt(byte endpoint) => Note("clear halt");

        public Status SetHub(uint ports, uint thinkTime) => Note("hub");

        public Status ReserveAddress(uint port) => Note("reserve");

        public Status AttachPort(uint port, UsbSpeed speed) => Note("attach");

        public Status DetachPort(uint port) => Note("detach");

        public Status HubResult(out Status result)
        {
            result = Status.Ok;
            return Note("result");
        }

        private Status Note(string call)
        {
            Calls.Add(call);
            return Status.Ok;
        }
    }
}
