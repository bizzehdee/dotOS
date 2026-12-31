#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>The network part of the LAN9512 and LAN9514 (#134), as in the Raspberry Pi 3B: 100 Mbit/s.</summary>
    internal sealed class Lan9500 : IChip
    {
        public const ushort Product = 0xEC00;

        private const uint Interrupts = 0x08;
        private const uint TransmitControl = 0x10;
        private const uint TransmitOn = 1 << 2;
        private const uint Hardware = 0x14;
        private const uint HardwareSilentWhenEmpty = 1 << 12;
        private const uint HardwarePadding = 3 << 9;
        private const uint HardwarePadding2 = 2 << 9;
        private const uint HardwareManyFrames = 1 << 5;
        private const uint HardwareReset = 1 << 3;
        private const uint HardwareBurst = 1 << 1;
        private const uint Lights = 0x24;
        private const uint LightsOn = 1 << 24 | 1 << 20 | 1 << 16;
        private const uint Flooding = 0x2C;
        private const uint FloodingLevels = 0x00F8_30A0;        // asks for a pause at 15.5 KiB, and no more at 3 KiB
        private const uint FloodingAsk = 0xF;                   // or, in half duplex, keeps the wire busy
        private const uint Burst = 0x38;
        private const uint Delay = 0x6C;
        private const uint DelayTime = 0x2000;                  // of 16.7 ns: 137 µs for more frames to come
        private const uint Mac = 0x100;
        private const uint MacDeafWhileSending = 1 << 23;
        private const uint MacFull = 1 << 20;
        private const uint MacAllMulticast = 1 << 19;
        private const uint MacEverything = 1 << 18;
        private const uint MacHash = 1 << 15 | 1 << 13;
        private const uint MacNoBroadcast = 1 << 11;
        private const uint MacSend = 1 << 3;
        private const uint MacReceive = 1 << 2;
        private const uint AddressHigh = 0x104;
        private const uint AddressLow = 0x108;
        private const uint PhyAccess = 0x114;
        private const uint PhyData = 0x118;
        private const uint Flow = 0x11C;
        private const uint FlowPause = 0xFFFF_0002;             // the longest pause, and pauses of the other end are followed
        private const uint Checksums = 0x130;

        private const uint FirstPart = 1 << 13;
        private const uint LastPart = 1 << 12;
        private const uint All = 0xFFFF_FFFF;

        private readonly ChipRegisters _registers;
        private readonly int _packet;

        public Lan9500(ChipRegisters registers, UsbSpeed speed)
        {
            _registers = registers;
            Phy = new Phy(registers, PhyAccess, PhyData, hasGigabit: false);
            var isHigh = speed == UsbSpeed.High;
            _packet = isHigh ? 512 : 64;
            ReadBytes = isHigh ? 37 * 512 : 129 * 64;
        }

        public Phy Phy { get; }

        public FrameLayout Layout => new FrameLayout(6, 16, 1 << 15);

        public int ReadBytes { get; }

        public uint MemoryCommand => 0x30;

        public Status Start(ulong address)
        {
            var status = _registers.Write(Hardware, HardwareReset);
            if (status == Status.Ok)
                status = _registers.Await(Hardware, HardwareReset, 0, out _);
            if (status == Status.Ok)
                status = _registers.Write(AddressLow, (uint)address);
            if (status == Status.Ok)
                status = _registers.Write(AddressHigh, (uint)(address >> 32));
            if (status == Status.Ok)
                status = _registers.Write(Burst, (uint)(ReadBytes / _packet));
            if (status == Status.Ok)
                status = _registers.Write(Delay, DelayTime);
            if (status == Status.Ok)
                status = _registers.Change(Hardware, HardwarePadding, HardwareSilentWhenEmpty | HardwarePadding2 | HardwareManyFrames | HardwareBurst);
            if (status == Status.Ok)
                status = _registers.Write(Interrupts, All);
            if (status == Status.Ok)
                status = _registers.Change(Lights, 0, LightsOn);
            if (status == Status.Ok)
                status = _registers.Write(Flow, 0);
            if (status == Status.Ok)
                status = _registers.Write(Flooding, FloodingLevels);
            if (status == Status.Ok)
                status = _registers.Write(Checksums, 0);
            if (status == Status.Ok)
                status = Phy.Start();
            if (status == Status.Ok)
                status = _registers.Change(Mac, MacEverything | MacHash | MacNoBroadcast, MacAllMulticast | MacSend | MacReceive);
            return status == Status.Ok ? _registers.Write(TransmitControl, TransmitOn) : status;
        }

        public Status Follow(LinkState link)
        {
            if (link.Megabits == 0)
                return Status.Ok;
            var status = link.IsFull ? _registers.Change(Mac, MacDeafWhileSending, MacFull) : _registers.Change(Mac, MacFull, MacDeafWhileSending);
            if (status == Status.Ok)
                status = _registers.Write(Flow, link.HasPause ? FlowPause : 0);
            return status == Status.Ok ? _registers.Write(Flooding, FloodingLevels | (link.HasPause || !link.IsFull ? FloodingAsk : 0)) : status;
        }

        public void WriteHead(Span<byte> head, int length)
        {
            MicrochipCard.Write32(head, 0, (uint)length | FirstPart | LastPart);
            MicrochipCard.Write32(head, 4, (uint)length);
        }
    }
}
