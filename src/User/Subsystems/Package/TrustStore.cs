#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.Subsystems;
using DotKernel.Tls;

namespace DotKernel.PackageSubsystem
{
    /// <summary>An authority that is or could be trusted (#93).</summary>
    internal sealed class Authority
    {
        public Authority(Certificate certificate, long lastIssue, bool isAdded)
        {
            Certificate = certificate;
            LastIssue = lastIssue;
            IsAdded = isAdded;
            Fingerprint = Encodings.ToHex(Sha256.Hash(certificate.Encoded));
            SubjectHash = Sha256.Hash(certificate.Subject);
        }

        public Certificate Certificate { get; }

        /// <summary>The latest beginning of a server's certificate that is believed.</summary>
        public long LastIssue { get; }

        /// <summary>By the owner.</summary>
        public bool IsAdded { get; }

        /// <summary>The SHA-256 of its certificate, as everybody shows it, in small letters.</summary>
        public string Fingerprint { get; }

        public byte[] SubjectHash { get; }
    }

    /// <summary>
    /// Whose word counts for who a server is (#93): the authorities of the image, less those that the owner removed, and those that they added. The owner's changes are on the
    /// system volume, where only Package writes. When they are there and cannot be read nobody is trusted: somebody may have been removed. For one thread at a time.
    /// </summary>
    internal sealed class TrustStore
    {
        /// <summary>In <c>/Apps</c>, where no app can have this name.</summary>
        public const string DirectoryName = "trusted authorities";

        public const int MaxListBytes = 1024 * 1024;

        private const string CopiesName = "changes";
        private const int MaxAdded = 64;
        private const int MaxRemoved = 1024;
        private const int LeastFingerprint = 8;             // so that a typing error does not hit another
        private const byte RemovedEntry = 1;
        private const byte AddedEntry = 2;

        // "DKROOTS1"
        private static readonly byte[] s_magic = { 0x44, 0x4B, 0x52, 0x4F, 0x4F, 0x54, 0x53, 0x31 };

        private readonly OpenedDirectory _files;
        private readonly TwoCopies _changes = new TwoCopies(CopiesName);
        private readonly List<Authority> _own = new List<Authority>();
        private readonly List<Authority> _added = new List<Authority>();
        private readonly List<string> _removed = new List<string>();
        private bool _isLoaded;

        /// <param name="files"><c>/Apps</c>.</param>
        public TrustStore(OpenedDirectory files) => _files = files;

        /// <summary>The image's list, as <c>dk-roots</c> made it. False when it is not whole; then nobody of it is trusted.</summary>
        public bool Use(byte[] list)
        {
            _own.Clear();
            var at = s_magic.Length;
            if (list.Length < at + 4 || !new ReadOnlySpan<byte>(list).Slice(0, at).SequenceEqual(s_magic))
                return false;
            var count = Number(list, at, 4);
            at += 4;
            for (ulong i = 0; i < count; i++)
            {
                var left = list.Length - at - 12;
                var length = left < 0 ? 0 : Number(list, at + 8, 4);
                if (left < 0 || length > (ulong)left || Certificate.Read(new ReadOnlySpan<byte>(list).Slice(at + 12, (int)length)) is not { } certificate)
                {
                    _own.Clear();
                    return false;
                }

                _own.Add(new Authority(certificate, (long)Number(list, at, 8), false));
                at += 12 + (int)length;
            }

            if (at == list.Length)
                return true;
            _own.Clear();
            return false;
        }

        /// <summary>The trusted one at <paramref name="index"/> of those by a name; <see cref="Status.NotFound"/> past the last.</summary>
        /// <param name="subjectHash">The SHA-256 of the name as certificates have it.</param>
        public Status Find(ReadOnlySpan<byte> subjectHash, uint index, out Authority? authority)
        {
            authority = null;
            var status = Load();
            if (status != Status.Ok)
                return status;
            foreach (var list in new[] { _added, _own })
            {
                foreach (var each in list)
                {
                    if (!subjectHash.SequenceEqual(each.SubjectHash) || IsRemoved(each) || index-- != 0)
                        continue;
                    authority = each;
                    return Status.Ok;
                }
            }

            return Status.NotFound;
        }

        /// <summary>Any at <paramref name="index"/>, the owner's first; <see cref="Status.NotFound"/> past the last.</summary>
        public Status At(uint index, out Authority? authority, out bool isTrusted)
        {
            authority = null;
            isTrusted = false;
            var status = Load();
            if (status != Status.Ok)
                return status;
            var count = (uint)_added.Count;
            if (index >= count + (uint)_own.Count)
                return Status.NotFound;
            authority = index < count ? _added[(int)index] : _own[(int)(index - count)];
            isTrusted = !IsRemoved(authority);
            return Status.Ok;
        }

        /// <param name="file">A certificate, as it is or in the text form (PEM).</param>
        public Status Add(byte[] file, out Authority? authority, out string problem)
        {
            authority = null;
            problem = "the system volume cannot be used";
            var status = Load();
            if (status != Status.Ok)
                return status;
            problem = "it is no certificate, or more than one";
            if (Decode(file) is not { } encoded || Certificate.Read(encoded) is not { } certificate)
                return Status.InvalidArgument;
            problem = "it is not an authority's, or has a key that is not taken";
            if (!certificate.CanBeRoot)
                return Status.InvalidArgument;
            problem = "it is only for some names, which cannot be kept to for an authority that is added";
            if (certificate.HasNameConstraints)
                return Status.NotImplemented;
            authority = new Authority(certificate, long.MaxValue, true);
            foreach (var each in _own)
            {
                if (each.Fingerprint == authority.Fingerprint)
                {
                    authority = each;
                    status = SetTrusted(each, true);
                    problem = status == Status.AlreadyExists ? "it is there already" : "the system volume cannot be used";
                    return status;
                }
            }

            problem = "it is there already";
            foreach (var each in _added)
            {
                if (each.Fingerprint == authority.Fingerprint)
                    return Status.AlreadyExists;
            }

            problem = "there are too many";
            if (_added.Count == MaxAdded)
                return Status.QuotaExceeded;
            problem = "the system volume cannot be used";
            _added.Add(authority);
            return Save();
        }

        /// <summary>Removes one, or takes back that it was. One that the owner added is gone then.</summary>
        /// <param name="fingerprint">The start of it, at least 8 digits and only one authority's. <see cref="Status.NotFound"/> for another.</param>
        public Status SetTrusted(string fingerprint, bool isTrusted, out Authority? authority)
        {
            authority = null;
            var status = Load();
            if (status != Status.Ok)
                return status;
            if (fingerprint.Length < LeastFingerprint)
                return Status.NotFound;
            foreach (var list in new[] { _added, _own })
            {
                foreach (var each in list)
                {
                    if (!each.Fingerprint.StartsWith(fingerprint))
                        continue;
                    if (authority != null)
                        return Status.NotFound;
                    authority = each;
                }
            }

            return authority == null ? Status.NotFound : SetTrusted(authority, isTrusted);
        }

        private Status SetTrusted(Authority authority, bool isTrusted)
        {
            if (isTrusted == !IsRemoved(authority))
                return Status.AlreadyExists;
            if (authority.IsAdded)
                _added.Remove(authority);
            else if (isTrusted)
                _removed.Remove(authority.Fingerprint);
            else if (_removed.Count == MaxRemoved)
                return Status.QuotaExceeded;
            else
                _removed.Add(authority.Fingerprint);
            return Save();
        }

        private bool IsRemoved(Authority authority) => !authority.IsAdded && _removed.Contains(authority.Fingerprint);

        // The owner's changes, once. While there is no system volume there are none.
        private Status Load()
        {
            if (_isLoaded)
                return Status.Ok;
            _added.Clear();
            _removed.Clear();
            var status = _files.OpenDirectory(DirectoryName, FileRights.Read, out var directory);
            if (status == Status.NotFound)
                return Status.Ok;
            if (status != Status.Ok)
                return status;
            status = _changes.Load(directory, out var content, out var isDamaged);
            directory.Close();
            if (status != Status.Ok)
                return status;
            if (isDamaged || (content != null && !TryRead(content)))
            {
                _added.Clear();
                _removed.Clear();
                return Status.DeviceError;
            }

            _isLoaded = true;
            return Status.Ok;
        }

        private Status Save()
        {
            var content = new List<byte>();
            foreach (var each in _removed)
            {
                content.Add(RemovedEntry);
                Append(content, FromHex(each));
            }

            foreach (var each in _added)
            {
                content.Add(AddedEntry);
                var length = each.Certificate.Encoded.Length;
                for (var i = 0; i < 4; i++)
                    content.Add((byte)(length >> (8 * i)));
                Append(content, each.Certificate.Encoded);
            }

            var status = _isLoaded ? Status.Ok : _files.MakeDirectory(DirectoryName);
            if (status == Status.AlreadyExists)
                status = Status.Ok;
            OpenedDirectory? directory = null;
            if (status == Status.Ok)
                status = _files.OpenDirectory(DirectoryName, FileRights.Read | FileRights.Write, out directory);
            if (status == Status.Ok && !_isLoaded)
            {
                // The volume may have come since, with changes from before: those count, and the caller has to try again.
                status = _changes.Load(directory!, out var before, out var isDamaged);
                if (status == Status.Ok && (before != null || isDamaged))
                    status = Status.WouldBlock;
            }

            if (status == Status.Ok)
                status = _changes.Save(directory!, content.ToArray());
            directory?.Close();
            // After a failure the disk says what counts.
            _isLoaded = status == Status.Ok;
            return status;
        }

        private bool TryRead(byte[] content)
        {
            for (var at = 0; at < content.Length;)
            {
                var kind = content[at++];
                if (kind == RemovedEntry && content.Length - at >= Sha256.HashBytes)
                {
                    _removed.Add(Encodings.ToHex(new ReadOnlySpan<byte>(content).Slice(at, Sha256.HashBytes).ToArray()));
                    at += Sha256.HashBytes;
                    continue;
                }

                if (kind != AddedEntry || content.Length - at < 4)
                    return false;
                var length = Number(content, at, 4);
                at += 4;
                if (length > (ulong)(content.Length - at) || Certificate.Read(new ReadOnlySpan<byte>(content).Slice(at, (int)length)) is not { } certificate)
                    return false;
                _added.Add(new Authority(certificate, long.MaxValue, true));
                at += (int)length;
            }

            return true;
        }

        private static byte[]? Decode(byte[] file)
        {
            if (file.Length != 0 && file[0] == 0x30)
                return file;
            return Pem.Certificates(ByteText.Read(file)) is { Count: 1 } certificates ? certificates[0] : null;
        }

        private static ulong Number(byte[] from, int at, int bytes)
        {
            ulong number = 0;
            for (var i = 0; i < bytes; i++)
                number |= (ulong)from[at + i] << (8 * i);
            return number;
        }

        private static byte[] FromHex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)((Digit(text[2 * i]) << 4) | Digit(text[(2 * i) + 1]));
            return bytes;
        }

        private static int Digit(char c) => c <= '9' ? c - '0' : c - 'a' + 10;

        private static void Append(List<byte> to, byte[] bytes)
        {
            foreach (var each in bytes)
                to.Add(each);
        }
    }
}
