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

        private readonly uint[] _savedBars = new uint[Type0Bars];
        private MsiXEntry[] _msiX = new MsiXEntry[0];
        private bool _isSaved;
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

        /// <summary>Before the machine sleeps, once the driver leaves the device alone. Only for a device, not for a bridge.</summary>
        public void Save()
        {
            _isSaved = !IsGone && (Space.Read8(HeaderTypeRegister) & 0x7F) == 0;
            if (!_isSaved)
                return;
            _savedCommand = Space.Read16(CommandRegister);
            _savedCacheLine = Space.Read8(CacheLineRegister);
            _savedInterruptLine = Space.Read8(InterruptLineRegister);
            for (var i = 0; i < Type0Bars; i++)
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
        /// After it, before the driver touches the device. False when the function is not there any more. Nothing happens without <see cref="Save"/>.
        /// </summary>
        public bool Restore()
        {
            if (IsGone)
                return false;
            if (!_isSaved)
                return true;
            _isSaved = false;
            // It may answer at no address while those are being written.
            Space.Write16(CommandRegister, 0);
            for (var i = 0; i < Type0Bars; i++)
                Space.Write32(FirstBar + 4 * (ulong)i, _savedBars[i]);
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
