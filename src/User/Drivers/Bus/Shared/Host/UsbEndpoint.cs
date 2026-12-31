#nullable enable
using System;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>An endpoint's descriptor (#82; USB 2.0 §9.6.6), once it is known to be one that the controller can be given.</summary>
    internal sealed class UsbEndpoint
    {
        public const int DescriptorBytes = 7;

        private const int Bulk = 2;
        private const int Interrupt = 3;
        private const int LeastOldInterval = 3;                 // 2^3 microframes: a frame
        private const int LargestOldInterval = 10;
        private const int LargestInterval = 15;

        private UsbEndpoint(byte address, bool isInterrupt, int packetBytes)
        {
            Address = address;
            IsInterrupt = isInterrupt;
            PacketBytes = packetBytes;
        }

        /// <summary>Its number, and 0x80 when it sends.</summary>
        public byte Address { get; }

        public bool IsIn => (Address & 0x80) != 0;

        /// <summary>Otherwise it is a bulk one.</summary>
        public bool IsInterrupt { get; }

        public int PacketBytes { get; }

        /// <summary>How many packets more than one it takes in a row.</summary>
        public int Burst { get; private set; }

        /// <summary>Of an interrupt endpoint: it is asked every 2^n * 125 µs.</summary>
        public int Interval { get; private set; }

        /// <summary>Its place among the device's pipes; for an xHCI controller also in the device's context (xHCI 1.2c §4.8.1).</summary>
        public int Index => (Address & 0xF) * 2 + (IsIn ? 1 : 0);

        /// <summary>Null for one that breaks the rules for its speed, and for an isochronous one, which nothing here can use.</summary>
        public static UsbEndpoint? Read(ReadOnlySpan<byte> descriptor, UsbSpeed speed)
        {
            if (descriptor.Length < DescriptorBytes)
                return null;
            var address = descriptor[2];
            var type = descriptor[3] & 3;
            var size = descriptor[4] | descriptor[5] << 8;
            var packet = size & 0x7FF;
            if ((address & 0x70) != 0 || (address & 0xF) == 0 || type is not (Bulk or Interrupt) || !IsPacketRight(type, packet, speed))
                return null;
            var endpoint = new UsbEndpoint(address, type == Interrupt, packet);
            if (type == Interrupt)
            {
                endpoint.Interval = IntervalOf(descriptor[6], speed);
                // Several packets in a microframe (§9.6.6): the controller takes them as a burst.
                var more = size >> 11 & 3;
                endpoint.Burst = speed == UsbSpeed.High && more != 3 ? more : 0;
            }

            return endpoint;
        }

        /// <summary>What a USB 3 device says besides (USB 3.2 §9.6.7), right after the endpoint's own descriptor.</summary>
        public void ReadCompanion(ReadOnlySpan<byte> descriptor)
        {
            if (descriptor.Length >= 6 && descriptor[2] <= 15)
                Burst = descriptor[2];
        }

        private static bool IsPacketRight(int type, int packet, UsbSpeed speed)
        {
            if (type == Interrupt)
                return packet != 0 && packet <= (speed == UsbSpeed.Low ? 8 : speed == UsbSpeed.Full ? 64 : 1024);
            return speed switch
            {
                UsbSpeed.Low => false,
                UsbSpeed.Full => packet is 8 or 16 or 32 or 64,
                UsbSpeed.High => packet == 512,
                _ => packet == 1024,
            };
        }

        // xHCI 1.2c §6.2.3.6: an old device counts frames of 8 microframes, and a new one gives the exponent.
        private static int IntervalOf(int said, UsbSpeed speed)
        {
            if (speed is UsbSpeed.Low or UsbSpeed.Full)
            {
                var exponent = LeastOldInterval;
                while (exponent < LargestOldInterval && 2 << exponent <= said * 8)
                    exponent++;
                return exponent;
            }

            return said < 1 ? 0 : said - 1 < LargestInterval ? said - 1 : LargestInterval;
        }
    }
}
