using System;

namespace DotOS.Drivers
{
    /// <summary>What a function forgets while the machine sleeps (#109), kept in the meantime and given back.</summary>
    public sealed partial class PciConfig
    {
        private const byte CapabilityExpress = 0x10;
        private const ulong ExpressCapabilities = 0x02;
        private const ulong DeviceControl = 0x08;
        private const ulong LinkControl = 0x10;
        private const ulong DeviceControl2 = 0x28;
        private const ulong CacheLineRegister = 0x0C;
        private const ulong InterruptLineRegister = 0x3C;
        private const ushort ExpressVersion = 0xF;
        private const ulong Identity = 0x00;
        private const ulong FirstBridgeWindow = 0x18;       // the bus numbers, then what passes through
        private const ulong BridgeIoWindow = 0x1C;          // beside its status, where a one clears
        private const ulong BridgeControl = 0x3E;
        private const int BridgeWindows = 7;

        private readonly uint[] _savedWindows = new uint[BridgeWindows];
        private readonly uint[] _savedBars = new uint[Type0Bars];
        private MsiXEntry[] _msiX = new MsiXEntry[0];
        private bool _isSaved;
        private bool _isBridge;
        private uint _savedIdentity;
        private ushort _savedBridgeControl;
        private ushort _savedCommand;
        private byte _savedCacheLine;
        private byte _savedInterruptLine;
        private ushort _savedDeviceControl;
        private ushort _savedLinkControl;
        private ushort _savedDeviceControl2;
        private ushort _savedMsiControl;
        private uint _savedMsiAddress;
        private uint _savedMsiUpper;
        private ushort _savedMsiData;
        private ushort _savedMsiXControl;

        /// <summary>Before the machine sleeps, once the driver leaves the device alone.</summary>
        public void Save()
        {
            var header = Space.Read8(HeaderTypeRegister) & 0x7F;
            _isSaved = !IsGone && header <= 1;
            if (!_isSaved)
                return;
            _isBridge = header == 1;
            _savedIdentity = Space.Read32(Identity);
            for (var i = 0; _isBridge && i < BridgeWindows; i++)
                _savedWindows[i] = ReadWindow(FirstBridgeWindow + 4 * (ulong)i);
            _savedBridgeControl = _isBridge ? Space.Read16(BridgeControl) : (ushort)0;
            _savedCommand = Space.Read16(CommandRegister);
            _savedCacheLine = Space.Read8(CacheLineRegister);
            _savedInterruptLine = Space.Read8(InterruptLineRegister);
            for (var i = 0; i < Bars; i++)
                _savedBars[i] = Space.Read32(FirstBar + 4 * (ulong)i);
            var express = FindCapability(CapabilityExpress);
            if (express != 0)
            {
                _savedDeviceControl = Space.Read16(express + DeviceControl);
                _savedLinkControl = Space.Read16(express + LinkControl);
                _savedDeviceControl2 = HasSecondControl(express) ? Space.Read16(express + DeviceControl2) : (ushort)0;
            }

            var msi = FindCapability(CapabilityMsi);
            if (msi != 0)
            {
                _savedMsiControl = Space.Read16(msi + 2);
                var is64 = (_savedMsiControl & Msi64Bit) != 0;
                _savedMsiAddress = Space.Read32(msi + 4);
                _savedMsiUpper = is64 ? Space.Read32(msi + 8) : 0;
                _savedMsiData = Space.Read16(msi + (is64 ? 12UL : 8UL));
            }

            var msiX = FindCapability(CapabilityMsiX);
            _savedMsiXControl = msiX == 0 ? (ushort)0 : Space.Read16(msiX + 2);
        }

        /// <summary>
        /// After it, before the driver touches the device. False when the function is not there any more, or another is in its place, which is left alone.
        /// Nothing happens without <see cref="Save"/>.
        /// </summary>
        public bool Restore()
        {
            if (IsGone)
                return false;
            if (!_isSaved)
                return true;
            if (Space.Read32(Identity) != _savedIdentity)
                return false;
            _isSaved = false;
            // It may answer at no address while those are being written.
            Space.Write16(CommandRegister, 0);
            for (var i = 0; i < Bars; i++)
                Space.Write32(FirstBar + 4 * (ulong)i, _savedBars[i]);
            for (var i = 0; _isBridge && i < BridgeWindows; i++)
                WriteWindow(FirstBridgeWindow + 4 * (ulong)i, _savedWindows[i]);
            if (_isBridge)
                Space.Write16(BridgeControl, _savedBridgeControl);
            Space.Write8(CacheLineRegister, _savedCacheLine);
            Space.Write8(InterruptLineRegister, _savedInterruptLine);
            var express = FindCapability(CapabilityExpress);
            if (express != 0)
            {
                Space.Write16(express + DeviceControl, _savedDeviceControl);
                Space.Write16(express + LinkControl, _savedLinkControl);
                if (HasSecondControl(express))
                    Space.Write16(express + DeviceControl2, _savedDeviceControl2);
            }

            var msi = FindCapability(CapabilityMsi);
            if (msi != 0)
            {
                var is64 = (_savedMsiControl & Msi64Bit) != 0;
                Space.Write32(msi + 4, _savedMsiAddress);
                if (is64)
                    Space.Write32(msi + 8, _savedMsiUpper);
                Space.Write16(msi + (is64 ? 12UL : 8UL), _savedMsiData);
                Space.Write16(msi + 2, _savedMsiControl);
            }

            // The table is in the device's memory, so that has to answer first.
            Space.Write16(CommandRegister, (ushort)(_savedCommand & ~(ushort)PciCommand.BusMaster));
            var msiX = FindCapability(CapabilityMsiX);
            if (msiX != 0)
            {
                Space.Write16(msiX + 2, (ushort)(_savedMsiXControl | MsiXFunctionMask));
                foreach (var entry in _msiX)
                    entry.Write();
                Space.Write16(msiX + 2, _savedMsiXControl);
            }

            Space.Write16(CommandRegister, _savedCommand);
            return true;
        }

        private int Bars => _isBridge ? Type1Bars : Type0Bars;

        private uint ReadWindow(ulong at) => at == BridgeIoWindow ? Space.Read16(at) : Space.Read32(at);

        private void WriteWindow(ulong at, uint value)
        {
            if (at == BridgeIoWindow)
                Space.Write16(at, (ushort)value);
            else
                Space.Write32(at, value);
        }

        private bool HasSecondControl(ulong express) => (Space.Read16(express + ExpressCapabilities) & ExpressVersion) >= 2;

        // The driver may not read the table back: it is written from what it was given.
        private MsiXEntry Remember(RegisterBlock table, ulong at, ulong address, uint data)
        {
            var entry = new MsiXEntry(table, at, address, data);
            for (var i = 0; i < _msiX.Length; i++)
            {
                if (_msiX[i].At != at)
                    continue;
                _msiX[i] = entry;
                return entry;
            }

            var more = new MsiXEntry[_msiX.Length + 1];
            Array.Copy(_msiX, more, _msiX.Length);
            more[_msiX.Length] = entry;
            _msiX = more;
            return entry;
        }

        private sealed class MsiXEntry
        {
            private readonly RegisterBlock _table;
            private readonly ulong _address;
            private readonly uint _data;

            public MsiXEntry(RegisterBlock table, ulong at, ulong address, uint data)
            {
                _table = table;
                At = at;
                _address = address;
                _data = data;
            }

            public ulong At { get; }

            public void Write()
            {
                _table.Write32(At, (uint)_address);
                _table.Write32(At + 4, (uint)(_address >> 32));
                _table.Write32(At + 8, _data);
                _table.Write32(At + 12, _table.Read32(At + 12) & ~MsiXVectorMasked);
            }
        }
    }
}
