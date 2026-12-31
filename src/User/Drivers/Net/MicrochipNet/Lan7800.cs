#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>The LAN7800, and the network part of the LAN7515 in the Raspberry Pi 3B+ (#134): a gigabit, of which USB 2 lets a part through.</summary>
    internal sealed class Lan7800 : IChip
    {
        public const ushort Product = 0x7800;

        private const uint Interrupts = 0x0C;
        private const uint Hardware = 0x10;
        private const uint HardwareClocks = 1 << 25 | 1 << 24;
        private const uint HardwareLights = 1 << 21 | 1 << 20;
        private const uint HardwareManyFrames = 1 << 4;
        private const uint HardwareReset = 1 << 1;
        private const uint Power = 0x14;
        private const uint PowerReady = 1 << 7;
        private const uint PowerPhyReset = 1 << 4;
        private const uint Usb = 0x80;
        private const uint UsbSilentWhenEmpty = 1 << 6;
        private const uint UsbBurst = 1 << 5;
        private const uint Burst = 0x90;
        private const uint Delay = 0x94;
        private const uint DelayTime = 0x2000;
        private const uint Filter = 0xB0;
        private const uint FilterChecksums = 0xF << 11;
        private const uint FilterBroadcast = 1 << 10;
        private const uint FilterAllMulticast = 1 << 9;
        private const uint FilterAllOthers = 1 << 8;
        private const uint FilterTags = 1 << 7 | 1 << 6 | 1 << 5;
        private const uint FilterHashes = 1 << 3 | 1 << 2;
        private const uint FilterAddress = 1 << 1;
        private const uint ReceiveQueue = 0xC0;
        private const uint TransmitQueue = 0xC4;
        private const uint QueueOn = 1u << 31;
        private const uint QueueEmpty = 1 << 30;
        private const uint QueueIsOff = 1 << 20;
        private const uint ReceiveQueueEnd = 0xC8;
        private const uint TransmitQueueEnd = 0xCC;
        private const uint QueueBlocks = ((12 * 1024) - 512) / 512;
        private const uint QueueLevels = 0xD0;
        private const uint PauseLevels = 17 | 2 << 8;           // of 512 bytes: a pause from 8.5 KiB on, and none any more at 1 KiB
        private const uint Mac = 0x100;
        private const uint MacSaving = 1 << 17;
        private const uint MacGuesses = 1 << 12 | 1 << 11;
        private const uint MacFull = 1 << 3;
        private const uint MacSpeed = 3 << 1;
        private const uint MacSpeed1000 = 2 << 1;
        private const uint MacSpeed100 = 1 << 1;
        private const uint Receiver = 0x104;
        private const uint Sender = 0x108;
        private const uint PartOn = 1;
        private const uint PartIsOff = 2;
        private const uint ReceiverMost = 0x3FFFu << 16;
        private const uint ReceiverMostBytes = (1500 + 14 + 4 + 4) << 16;
        private const uint Flow = 0x10C;
        private const uint FlowPause = 1 << 30 | 1 << 29 | 0xFFFF;
        private const uint OwnHigh = 0x118;
        private const uint OwnLow = 0x11C;
        private const uint PhyAccess = 0x120;
        private const uint PhyData = 0x124;
        private const uint FilterHigh = 0x400;
        private const uint FilterLow = 0x404;
        private const uint FilterIsValid = 1u << 31;

        private const uint AddChecksum = 1 << 22;
        private const uint All = 0xFFFF_FFFF;
        private const int Packet = 512;

        private readonly ChipRegisters _registers;

        public Lan7800(ChipRegisters registers)
        {
            _registers = registers;
            Phy = new Phy(registers, PhyAccess, PhyData, hasGigabit: true);
        }

        public Phy Phy { get; }

        public FrameLayout Layout => new FrameLayout(10, 0, 1 << 22);

        public int ReadBytes => 32 * Packet;

        public uint MemoryCommand => 0x40;

        public Status Start(ulong address)
        {
            var status = _registers.Change(Hardware, 0, HardwareReset);
            if (status == Status.Ok)
                status = _registers.Await(Hardware, HardwareReset, 0, out _);
            if (status == Status.Ok)
                status = _registers.Write(OwnLow, (uint)address);
            if (status == Status.Ok)
                status = _registers.Write(OwnHigh, (uint)(address >> 32));
            if (status == Status.Ok)
                status = _registers.Write(FilterLow, (uint)address);
            if (status == Status.Ok)
                status = _registers.Write(FilterHigh, (uint)(address >> 32) | FilterIsValid);
            if (status == Status.Ok)
                status = _registers.Change(Usb, 0, UsbSilentWhenEmpty | UsbBurst);
            if (status == Status.Ok)
                status = _registers.Write(Burst, (uint)(ReadBytes / Packet));
            if (status == Status.Ok)
                status = _registers.Write(Delay, DelayTime);
            if (status == Status.Ok)
                status = _registers.Change(Hardware, 0, HardwareManyFrames | HardwareClocks | HardwareLights);
            if (status == Status.Ok)
                status = _registers.Write(ReceiveQueueEnd, QueueBlocks);
            if (status == Status.Ok)
                status = _registers.Write(TransmitQueueEnd, QueueBlocks);
            if (status == Status.Ok)
                status = _registers.Write(Interrupts, All);
            if (status == Status.Ok)
                status = _registers.Write(Flow, 0);
            if (status == Status.Ok)
                status = _registers.Write(QueueLevels, 0);
            if (status == Status.Ok)
                status = _registers.Change(Filter, FilterChecksums | FilterAllOthers | FilterTags | FilterHashes, FilterBroadcast | FilterAllMulticast | FilterAddress);
            if (status == Status.Ok)
                status = _registers.Change(Power, 0, PowerPhyReset);
            if (status == Status.Ok)
                status = _registers.Await(Power, PowerPhyReset | PowerReady, PowerReady, out _);
            // It can find out the speed for itself, but not when to stop for it.
            if (status == Status.Ok)
                status = _registers.Change(Mac, MacGuesses | MacSaving, 0);
            if (status == Status.Ok)
                status = _registers.Change(Receiver, ReceiverMost, ReceiverMostBytes);
            return status == Status.Ok ? Phy.Start() : status;
        }

        // It takes another speed only while nothing goes through.
        public Status Follow(LinkState link)
        {
            var status = TurnOff(Receiver, PartOn, PartIsOff);
            if (status == Status.Ok)
                status = TurnOff(Sender, PartOn, PartIsOff);
            if (status == Status.Ok)
                status = TurnOff(ReceiveQueue, QueueOn, QueueIsOff);
            if (status == Status.Ok)
                status = TurnOff(TransmitQueue, QueueOn, QueueIsOff);
            if (status != Status.Ok || link.Megabits == 0)
                return status;
            var speed = link.Megabits == 1000 ? MacSpeed1000 : link.Megabits == 100 ? MacSpeed100 : 0;
            status = _registers.Change(Mac, MacSpeed | MacFull, speed | (link.IsFull ? MacFull : 0));
            if (status == Status.Ok)
                status = _registers.Write(QueueLevels, PauseLevels);
            if (status == Status.Ok)
                status = _registers.Write(Flow, link.HasPause ? FlowPause : 0);
            if (status == Status.Ok)
                status = _registers.Change(ReceiveQueue, 0, QueueEmpty);
            if (status == Status.Ok)
                status = _registers.Change(TransmitQueue, 0, QueueEmpty);
            if (status == Status.Ok)
                status = _registers.Change(Sender, 0, PartOn);
            if (status == Status.Ok)
                status = _registers.Change(TransmitQueue, 0, QueueOn);
            if (status == Status.Ok)
                status = _registers.Change(ReceiveQueue, 0, QueueOn);
            return status == Status.Ok ? _registers.Change(Receiver, 0, PartOn) : status;
        }

        public void WriteHead(Span<byte> head, int length)
        {
            MicrochipCard.Write32(head, 0, (uint)length | AddChecksum);
            MicrochipCard.Write32(head, 4, 0);
        }

        private Status TurnOff(uint register, uint on, uint isOff)
        {
            var status = _registers.Read(register, out var value);
            if (status != Status.Ok || (value & on) == 0)
                return status;
            status = _registers.Write(register, value & ~on);
            return status == Status.Ok ? _registers.Await(register, isOff, isOff, out _) : status;
        }
    }
}
