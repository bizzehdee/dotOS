using DotKernel.Hal.DeviceTree;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// What the VideoCore is asked, through its mailbox's property channel (raspberrypi/firmware wiki, "Mailbox property interface"): a list of
    /// tags in memory, which it answers in place.
    /// </summary>
    internal unsafe struct Mailbox
    {
        private const ulong Read = 0x00;
        private const ulong ReadStatus = 0x18;
        private const ulong Write = 0x20;
        private const ulong WriteStatus = 0x38;
        private const uint StatusFull = 1u << 31;
        private const uint StatusEmpty = 1u << 30;
        private const uint PropertyChannel = 8;
        private const uint Answered = 1u << 31;
        private const ulong AnswerMicroseconds = 1_000_000;

        /// <summary>Where the VideoCore sees our memory past its cache.</summary>
        private const uint Uncached = 0xC000_0000;

        private const uint TagSetPower = 0x0002_8001;
        private const uint PowerUsb = 3;
        private const uint PowerOn = 1;
        private const uint PowerWait = 2;                           // when asked: until it is stable
        private const uint PowerNoDevice = 2;                       // in the answer
        private const uint TagClockRate = 0x0003_0002;
        private const uint ClockUart = 2;
        private const uint TagDisplaySize = 0x0004_0003;
        private const uint TagSetDisplaySize = 0x0004_8003;
        private const uint TagSetBufferSize = 0x0004_8004;
        private const uint TagSetDepth = 0x0004_8005;
        private const uint TagSetPixelOrder = 0x0004_8006;
        private const uint TagSetOffset = 0x0004_8009;
        private const uint TagAllocate = 0x0004_0001;
        private const uint TagPitch = 0x0004_0008;
        private const uint BitsPerPixel = 32;
        private const uint MaxPixels = 8192;

        private static Message s_message;

        private readonly ulong _registers;

        public Mailbox(FlattenedDeviceTree tree)
        {
            _registers = tree.TryFindRegisters("brcm,bcm2835-mbox", 0, out _, out var registers, out _) ? registers : 0;
        }

        public bool TryGetSerialClock(out uint rate)
        {
            var words = Begin();
            words[2] = TagClockRate;
            words[3] = 8;
            words[5] = ClockUart;
            var isAnswered = TrySend(8);
            rate = words[6];
            return isAnswered && (words[4] & Answered) != 0 && rate != 0;
        }

        /// <summary>The USB controller has no power when the firmware has started from the card (#132), and drivers do not reach this mailbox.</summary>
        public bool TryPowerUsb()
        {
            var words = Begin();
            words[2] = TagSetPower;
            words[3] = 8;
            words[5] = PowerUsb;
            words[6] = PowerOn | PowerWait;
            return TrySend(8) && (words[4] & Answered) != 0 && (words[6] & (PowerOn | PowerNoDevice)) == PowerOn;
        }

        /// <summary>A framebuffer as large as the screen shows. None without a screen.</summary>
        public bool TryGetFramebuffer(out Framebuffer framebuffer)
        {
            framebuffer = default;
            var words = Begin();
            words[2] = TagDisplaySize;
            words[3] = 8;
            if (!TrySend(8) || (words[4] & Answered) == 0)
                return false;
            var width = words[5];
            var height = words[6];
            if (width == 0 || height == 0 || width > MaxPixels || height > MaxPixels)
                return false;

            words = Begin();
            var at = 2;
            at = Add(words, at, TagSetDisplaySize, width, height);
            at = Add(words, at, TagSetBufferSize, width, height);
            at = Add(words, at, TagSetOffset, 0, 0);
            var depth = at;
            at = Add(words, at, TagSetDepth, BitsPerPixel, 0);
            var order = at;
            at = Add(words, at, TagSetPixelOrder, 0, 0);
            var buffer = at;
            at = Add(words, at, TagAllocate, 4096, 0);
            var pitch = at;
            at = Add(words, at, TagPitch, 0, 0);
            if (!TrySend(at) || words[depth + 3] != BitsPerPixel || (words[buffer + 2] & Answered) == 0)
                return false;
            framebuffer.Address = words[buffer + 3] & ~Uncached;
            framebuffer.Bytes = words[buffer + 4];
            framebuffer.Width = words[2 + 3];
            framebuffer.Height = words[2 + 4];
            framebuffer.Pitch = words[pitch + 3];
            framebuffer.IsRedFirst = words[order + 3] != 0;
            // It is what the kernel will let a driver write to: only if it holds what was asked for.
            return framebuffer.Address != 0 && framebuffer.Width != 0 && framebuffer.Height != 0
                && framebuffer.Pitch >= (ulong)framebuffer.Width * 4 && framebuffer.Bytes >= (ulong)framebuffer.Pitch * framebuffer.Height;
        }

        private static int Add(uint* words, int at, uint tag, uint first, uint second)
        {
            words[at] = tag;
            words[at + 1] = 8;
            words[at + 3] = first;
            words[at + 4] = second;
            return at + 5;
        }

        // An empty message. The list of tags starts at word 2.
        private static uint* Begin()
        {
            fixed (Message* message = &s_message)
            {
                // On a boundary of 64 bytes: a cache line of its own at both ends.
                var words = (uint*)(((ulong)message->Words + 63) & ~63UL);
                for (var i = 0; i < Message.Usable; i++)
                    words[i] = 0;
                return words;
            }
        }

        // The words up to end are the header and the tags.
        private bool TrySend(int end)
        {
            if (_registers == 0)
                return false;
            uint* words;
            fixed (Message* message = &s_message)
                words = (uint*)(((ulong)message->Words + 63) & ~63UL);
            words[0] = (uint)(end + 1) * 4;
            Machine.Clean((ulong)words, Message.Usable * 4);

            var address = ((uint)(ulong)words | Uncached) | PropertyChannel;
            var deadline = Machine.Deadline(AnswerMicroseconds);
            while ((Machine.Read32(_registers + WriteStatus) & StatusFull) != 0)
            {
                if (Machine.IsPast(deadline))
                    return false;
            }

            Machine.Barrier();
            Machine.Write32(_registers + Write, address);
            while (true)
            {
                while ((Machine.Read32(_registers + ReadStatus) & StatusEmpty) != 0)
                {
                    if (Machine.IsPast(deadline))
                        return false;
                }

                // Anything else is an answer to the firmware's own questions.
                if (Machine.Read32(_registers + Read) == address)
                    break;
            }

            Machine.Barrier();
            Machine.Clean((ulong)words, Message.Usable * 4);
            return words[1] == Answered;
        }

        private struct Message
        {
            public const int Usable = 48;
            public fixed uint Words[Usable + 16];
        }
    }
}
