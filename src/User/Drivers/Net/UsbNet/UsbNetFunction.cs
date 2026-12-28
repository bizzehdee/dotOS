#nullable enable

namespace DotKernel.Drivers.Net.UsbNet
{
    /// <summary>What an adapter says of itself (#87; CDC 1.2, ECM 1.2 and NCM 1.0): the device's word, of which only the lengths were checked.</summary>
    internal sealed class UsbNetFunction
    {
        private const byte InterfaceType = 4;
        private const byte EndpointType = 5;
        private const byte FunctionalType = 0x24;
        private const byte EthernetSubtype = 0x0F;
        private const byte BlocksSubtype = 0x1A;
        private const byte BlocksSubclass = 0x0D;
        private const byte DataClass = 0x0A;
        private const int BulkType = 2;
        private const int InterruptType = 3;

        private UsbNetFunction()
        {
        }

        /// <summary>The interface that takes the requests.</summary>
        public byte Control { get; private set; }

        /// <summary>The one that the frames go through, and its setting that has endpoints for them.</summary>
        public byte Data { get; private set; }

        public byte Setting { get; private set; }

        public byte In { get; private set; }

        public byte Out { get; private set; }

        public int InPacket { get; private set; }

        public int OutPacket { get; private set; }

        /// <summary>Where it tells of its link; 0 when it does not.</summary>
        public byte Notice { get; private set; }

        public int NoticePacket { get; private set; }

        /// <summary>Of the string that has its address.</summary>
        public byte AddressString { get; private set; }

        /// <summary>The most bytes in a frame.</summary>
        public int MostFrame { get; private set; }

        /// <summary>Several frames go in one transfer (NCM), and not each in one of its own (ECM).</summary>
        public bool HasBlocks { get; private set; }

        /// <summary>Of an NCM function, the requests that it takes.</summary>
        public byte Capabilities { get; private set; }

        /// <summary>Null when something is missing.</summary>
        public static UsbNetFunction? Read(byte[] all)
        {
            var found = new UsbNetFunction();
            var isData = false;
            byte setting = 0;
            for (var at = 0; at + 2 <= all.Length && all[at] >= 2 && at + all[at] <= all.Length; at += all[at])
            {
                var length = all[at];
                switch (all[at + 1])
                {
                    case InterfaceType when length >= 9:
                        isData = all[at + 5] == DataClass;
                        setting = all[at + 3];
                        if (isData)
                        {
                            found.Data = all[at + 2];
                        }
                        else
                        {
                            found.Control = all[at + 2];
                            found.HasBlocks = all[at + 6] == BlocksSubclass;
                        }

                        break;
                    case FunctionalType when length >= 13 && all[at + 2] == EthernetSubtype:
                        found.AddressString = all[at + 3];
                        found.MostFrame = all[at + 8] | all[at + 9] << 8;
                        break;
                    case FunctionalType when length >= 6 && all[at + 2] == BlocksSubtype:
                        found.Capabilities = all[at + 5];
                        break;
                    case EndpointType when length >= 7:
                        found.Take(isData, setting, all[at + 2], all[at + 3] & 3, (all[at + 4] | all[at + 5] << 8) & 0x7FF);
                        break;
                }
            }

            return found.In == 0 || found.Out == 0 || found.AddressString == 0 ? null : found;
        }

        // The first of each kind.
        private void Take(bool isData, byte setting, byte address, int type, int packet)
        {
            var isIn = (address & 0x80) != 0;
            if (packet == 0)
                return;
            if (!isData && isIn && type == InterruptType && Notice == 0)
            {
                Notice = address;
                NoticePacket = packet;
            }
            else if (isData && isIn && type == BulkType && In == 0)
            {
                In = address;
                InPacket = packet;
                Setting = setting;
            }
            else if (isData && !isIn && type == BulkType && Out == 0)
            {
                Out = address;
                OutPacket = packet;
            }
        }
    }
}
