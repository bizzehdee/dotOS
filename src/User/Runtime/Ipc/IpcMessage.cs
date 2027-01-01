using System;
using DotOS.Abi;

namespace DotOS.Ipc
{
    /// <summary>
    /// Builds one IPC message (#46): up to <see cref="IpcWire.MaxWords"/> words and <see cref="IpcWire.MaxCapabilities"/>
    /// capabilities, in the order <see cref="IpcWire"/> defines. Writing past either limit marks the message
    /// <see cref="Overflowed"/> rather than failing, so a caller checks once. Pure: compiled into the user runtime and into
    /// tests/Host.
    /// </summary>
    public unsafe struct IpcWriter
    {
        private fixed ulong _words[IpcWire.MaxWords];
        private fixed ulong _capabilities[IpcWire.MaxCapabilities];
        private int _count;
        private int _capabilityCount;
        private bool _overflowed;
        private int _memory;                    // a bit for each capability that is a memory object

        public int WordCount => _count;

        public int CapabilityCount => _capabilityCount;

        public bool Overflowed => _overflowed;

        public ulong Word(int index) => _words[index];

        public ulong Capability(int index) => _capabilities[index];

        /// <summary>Whether that one is a memory object, which moves to the receiver, or stays when there is no room for it there (#254).</summary>
        public bool IsMemory(int index) => (_memory & 1 << index) != 0;

        public void Clear()
        {
            _count = 0;
            _capabilityCount = 0;
            _overflowed = false;
            _memory = 0;
        }

        public void WriteUInt64(ulong value)
        {
            if (_count >= IpcWire.MaxWords)
            {
                _overflowed = true;
                return;
            }

            _words[_count++] = value;
        }

        public void WriteInt64(long value) => WriteUInt64((ulong)value);

        public void WriteUInt32(uint value) => WriteUInt64(value);

        public void WriteInt32(int value) => WriteUInt64((ulong)(long)value);

        public void WriteUInt16(ushort value) => WriteUInt64(value);

        public void WriteInt16(short value) => WriteUInt64((ulong)(long)value);

        public void WriteByte(byte value) => WriteUInt64(value);

        public void WriteSByte(sbyte value) => WriteUInt64((ulong)(long)value);

        public void WriteBoolean(bool value) => WriteUInt64(value ? 1UL : 0UL);

        public void WriteChar(char value) => WriteUInt64(value);

        public void WriteStatus(Status value) => WriteUInt64((ulong)value);

        /// <summary>A string: its length, then its characters; a null string is written as empty.</summary>
        public void WriteString(string value)
        {
            var text = value == null ? default : value.AsSpan();
            var words = IpcWire.StringWords(text.Length);
            if (words > IpcWire.MaxWords - _count)
            {
                _overflowed = true;
                return;
            }

            _words[_count++] = (ulong)text.Length;
            fixed (ulong* start = &_words[_count])
                IpcWire.PackChars(text, new Span<ulong>(start, words - 1));
            _count += words - 1;
        }

        public void WriteBytes(ReadOnlySpan<byte> value)
        {
            var words = IpcWire.ByteWords(value.Length);
            if (words > IpcWire.MaxWords - _count)
            {
                _overflowed = true;
                return;
            }

            _words[_count++] = (ulong)value.Length;
            fixed (ulong* start = &_words[_count])
                IpcWire.PackBytes(value, new Span<ulong>(start, words - 1));
            _count += words - 1;
        }

        public void WriteBytes(byte[] value) => WriteBytes(value == null ? default : new ReadOnlySpan<byte>(value));

        public void WriteEndpoint(Endpoint value) => WriteCapability(value.Handle);

        public void WriteNotification(Notification value) => WriteCapability(value.Handle);

        public void WriteMemoryObject(MemoryObject value)
        {
            if (_capabilityCount < IpcWire.MaxCapabilities)
                _memory |= 1 << _capabilityCount;
            WriteCapability(value.Handle);
        }

        public void WriteAnyCapability(Capability value) => WriteCapability(value.Handle);

        public void WriteCapability(ulong handle)
        {
            if (_capabilityCount >= IpcWire.MaxCapabilities)
            {
                _overflowed = true;
                return;
            }

            _capabilities[_capabilityCount++] = handle;
        }
    }

    /// <summary>
    /// Reads one IPC message (#46) in the order it was written. Reading past its words or capabilities marks it
    /// <see cref="Failed"/> and gives defaults, so a decoder checks once at the end. Pure: compiled into the user runtime and
    /// into tests/Host.
    /// </summary>
    public unsafe struct IpcReader
    {
        private fixed ulong _words[IpcWire.MaxWords];
        private fixed ulong _capabilities[IpcWire.MaxCapabilities];
        private int _count;
        private int _capabilityCount;
        private int _position;
        private int _capabilityPosition;
        private bool _failed;

        /// <summary>A reply's status (its label); for a request, the call's label.</summary>
        public ulong Label;

        public bool Failed => _failed;

        public int WordCount => _count;

        public int CapabilityCount => _capabilityCount;

        /// <summary>How many capabilities have been read so far: a dispatcher hands these, and only these, to the implementation (#123).</summary>
        public int CapabilitiesRead => _capabilityPosition;

        /// <summary>Capability <paramref name="index"/> of the message, below <see cref="CapabilityCount"/>, whether read or not.</summary>
        public ulong CapabilityAt(int index) => index >= 0 && index < _capabilityCount ? _capabilities[index] : 0;

        /// <summary>Fills the message: <paramref name="count"/> words and <paramref name="capabilities"/> capabilities, set with <see cref="SetWord"/> and <see cref="SetCapability"/>.</summary>
        public void Reset(ulong label, int count, int capabilities)
        {
            Label = label;
            _count = count < 0 ? 0 : count > IpcWire.MaxWords ? IpcWire.MaxWords : count;
            _capabilityCount = capabilities < 0 ? 0 : capabilities > IpcWire.MaxCapabilities ? IpcWire.MaxCapabilities : capabilities;
            _position = 0;
            _capabilityPosition = 0;
            _failed = false;
        }

        public void SetWord(int index, ulong value) => _words[index] = value;

        public void SetCapability(int index, ulong handle) => _capabilities[index] = handle;

        /// <summary>A copy of everything <paramref name="writer"/> wrote, read from the start.</summary>
        public void From(scoped ref IpcWriter writer, ulong label)
        {
            Reset(label, writer.WordCount, writer.CapabilityCount);
            for (var i = 0; i < writer.WordCount; i++)
                _words[i] = writer.Word(i);
            for (var i = 0; i < writer.CapabilityCount; i++)
                _capabilities[i] = writer.Capability(i);
        }

        public ulong ReadUInt64()
        {
            if (_position >= _count)
            {
                _failed = true;
                return 0;
            }

            return _words[_position++];
        }

        public long ReadInt64() => (long)ReadUInt64();

        public uint ReadUInt32() => (uint)Checked(ReadUInt64(), 0xFFFF_FFFF);

        public int ReadInt32() => (int)CheckedSigned((long)ReadUInt64(), -2147483648L, 2147483647L);

        public ushort ReadUInt16() => (ushort)Checked(ReadUInt64(), 0xFFFF);

        public short ReadInt16() => (short)CheckedSigned((long)ReadUInt64(), -32768, 32767);

        public byte ReadByte() => (byte)Checked(ReadUInt64(), 0xFF);

        public sbyte ReadSByte() => (sbyte)CheckedSigned((long)ReadUInt64(), -128, 127);

        public bool ReadBoolean() => Checked(ReadUInt64(), 1) != 0;

        public char ReadChar() => (char)Checked(ReadUInt64(), 0xFFFF);

        public Status ReadStatus() => (Status)ReadUInt64();

        public string ReadString()
        {
            var length = ReadUInt64();
            if (_failed || length > (ulong)(_count - _position) * 4)
            {
                _failed = true;
                return string.Empty;
            }

            var words = ((int)length + 3) / 4;
            var text = new string('\0', (int)length);
            fixed (char* characters = text)
            fixed (ulong* start = &_words[_position])
                IpcWire.UnpackChars(new ReadOnlySpan<ulong>(start, words), new Span<char>(characters, (int)length));
            _position += words;
            return text;
        }

        public byte[] ReadBytes()
        {
            var length = ReadUInt64();
            if (_failed || length > (ulong)(_count - _position) * 8)
            {
                _failed = true;
                return new byte[0];
            }

            var words = ((int)length + 7) / 8;
            var bytes = new byte[(int)length];
            fixed (ulong* start = &_words[_position])
                IpcWire.UnpackBytes(new ReadOnlySpan<ulong>(start, words), bytes);
            _position += words;
            return bytes;
        }

        public Endpoint ReadEndpoint() => new Endpoint(ReadCapability());

        public Notification ReadNotification() => new Notification(ReadCapability());

        public MemoryObject ReadMemoryObject() => new MemoryObject(ReadCapability());

        public Capability ReadAnyCapability() => new Capability(ReadCapability());

        public ulong ReadCapability()
        {
            if (_capabilityPosition >= _capabilityCount)
            {
                _failed = true;
                return 0;
            }

            return _capabilities[_capabilityPosition++];
        }

        // A word that must fit an unsigned type: anything above marks the message failed, as a malformed request is.
        private ulong Checked(ulong value, ulong maximum)
        {
            if (value > maximum)
                _failed = true;
            return value & maximum;
        }

        private long CheckedSigned(long value, long minimum, long maximum)
        {
            if (value < minimum || value > maximum)
            {
                _failed = true;
                return 0;
            }

            return value;
        }
    }
}
