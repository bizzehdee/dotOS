#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;

namespace DotKernel.Subsystems
{
    /// <summary>
    /// Something small that is on disk as a whole, old or new, whenever the power goes (#78, plan §14.2): two files, <c>name.a</c> and <c>name.b</c>,
    /// each with a sequence number and a hash over everything in it. The newest whole one counts, and a change is written over the other.
    /// </summary>
    internal sealed class TwoCopies
    {
        public const int MaxContent = 256 * 1024;

        private const int MagicBytes = 8;
        private const int HeaderBytes = MagicBytes + 8 + 4;     // the magic, the sequence number, how long the content is

        private readonly string _name;
        private ulong _sequence;            // 0: there is no whole copy
        private bool _isSecond;             // which one that is

        public TwoCopies(string name) => _name = name;

        // "DKCOPY1" and a new line.
        private static readonly byte[] Magic = { 0x44, 0x4B, 0x43, 0x4F, 0x50, 0x59, 0x31, 0x0A };

        /// <summary>
        /// The newest whole copy, null when there is none; <paramref name="isDamaged"/> then says that there was something. <paramref name="directory"/>
        /// has to be a session that ends when the volume goes, so that a file that is not found is really not there. After anything but Ok
        /// nothing is known, and nothing may be saved.
        /// </summary>
        public Status Load(OpenedDirectory directory, out byte[]? content, out bool isDamaged)
        {
            content = null;
            isDamaged = false;
            _sequence = 0;
            for (var i = 0; i < 2; i++)
            {
                var status = Read(directory, NameOf(i == 1), out var file);
                if (status == Status.NotFound)
                    continue;
                if (status != Status.Ok)
                    return status;
                if (!TryParse(file, out var sequence, out var found))
                {
                    isDamaged = true;
                    continue;
                }

                if (sequence <= _sequence)
                    continue;
                _sequence = sequence;
                _isSecond = i == 1;
                content = found;
            }

            isDamaged &= content == null;
            return Status.Ok;
        }

        /// <summary>Puts <paramref name="content"/> on disk; <see cref="Load"/> has to have succeeded before. After anything but Ok the last one still counts.</summary>
        public Status Save(OpenedDirectory directory, ReadOnlySpan<byte> content)
        {
            if (content.Length > MaxContent)
                return Status.InvalidArgument;
            var isSecond = _sequence != 0 && !_isSecond;
            var file = Make(_sequence + 1, content);
            var status = directory.OpenFile(NameOf(isSecond), FileRights.Write, FileCreation.IfMissing, out var opened);
            if (status != Status.Ok)
                return status;
            status = opened.Write(file);
            if (status == Status.Ok)
                status = opened.SetLength((ulong)file.Length);
            if (status == Status.Ok)
                status = opened.Flush();
            opened.Close();
            if (status != Status.Ok)
                return status;
            _sequence++;
            _isSecond = isSecond;
            return Status.Ok;
        }

        private static byte[] Make(ulong sequence, ReadOnlySpan<byte> content)
        {
            var file = new byte[HeaderBytes + content.Length + Sha256.HashBytes];
            var span = new Span<byte>(file);
            new ReadOnlySpan<byte>(Magic).CopyTo(span);
            for (var i = 0; i < 8; i++)
                file[MagicBytes + i] = (byte)(sequence >> (8 * i));
            for (var i = 0; i < 4; i++)
                file[MagicBytes + 8 + i] = (byte)(content.Length >> (8 * i));
            content.CopyTo(span.Slice(HeaderBytes));
            new ReadOnlySpan<byte>(Sha256.Hash(span.Slice(0, HeaderBytes + content.Length))).CopyTo(span.Slice(HeaderBytes + content.Length));
            return file;
        }

        private static bool TryParse(byte[] file, out ulong sequence, out byte[]? content)
        {
            sequence = 0;
            content = null;
            var span = new ReadOnlySpan<byte>(file);
            if (file.Length < HeaderBytes + Sha256.HashBytes || !ConstantTime.AreEqual(span.Slice(0, MagicBytes), Magic))
                return false;
            for (var i = 0; i < 8; i++)
                sequence |= (ulong)file[MagicBytes + i] << (8 * i);
            uint length = 0;
            for (var i = 0; i < 4; i++)
                length |= (uint)file[MagicBytes + 8 + i] << (8 * i);
            var end = file.Length - Sha256.HashBytes;
            if (sequence is 0 or ulong.MaxValue || length != (uint)(end - HeaderBytes)
                || !ConstantTime.AreEqual(Sha256.Hash(span.Slice(0, end)), span.Slice(end)))
                return false;
            content = new byte[length];
            span.Slice(HeaderBytes, (int)length).CopyTo(content);
            return true;
        }

        // A file that is longer than any copy comes back cut off, and so not whole.
        private static Status Read(OpenedDirectory directory, string name, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            var status = directory.OpenFile(name, FileRights.Read, FileCreation.Never, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Length(out var length);
            const int most = HeaderBytes + MaxContent + Sha256.HashBytes;
            var read = 0;
            if (status == Status.Ok)
            {
                bytes = new byte[length < most ? (int)length : most];
                status = file.Read(bytes, out read);
            }

            file.Close();
            return status == Status.Ok && read != bytes.Length ? Status.PeerDied : status;
        }

        private string NameOf(bool isSecond) => _name + (isSecond ? ".b" : ".a");
    }
}
