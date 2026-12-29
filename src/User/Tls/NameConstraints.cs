#nullable enable

using System;
using System.Collections.Generic;

namespace DotKernel.Tls
{
    /// <summary>For which names an authority may give certificates (RFC 5280 §4.2.1.10, #93).</summary>
    internal sealed class NameConstraints
    {
        // Context-specific tags of a GeneralName.
        public const byte DnsName = DerReader.Primitive | 2;
        public const byte DirectoryName = DerReader.Constructed | 4;
        public const byte Address = DerReader.Primitive | 7;

        private readonly List<Subtree> _permitted = new List<Subtree>();
        private readonly List<Subtree> _excluded = new List<Subtree>();

        /// <summary>Null when it cannot be read, or says something that this does not know.</summary>
        public static NameConstraints? Read(DerReader extension)
        {
            var made = new NameConstraints();
            if (!extension.TryRead(DerReader.Sequence, out var lists) || !extension.IsAtEnd || lists.IsAtEnd)
                return null;
            if (lists.IsNext(DerReader.Constructed | 0) && (!lists.TryRead(DerReader.Constructed | 0, out var permitted) || !TryRead(permitted, made._permitted)))
                return null;
            if (lists.IsNext(DerReader.Constructed | 1) && (!lists.TryRead(DerReader.Constructed | 1, out var excluded) || !TryRead(excluded, made._excluded)))
                return null;
            return lists.IsAtEnd ? made : null;
        }

        /// <summary>How many comparisons <see cref="Allows(Certificate)"/> may take.</summary>
        public long Comparisons(Certificate certificate) =>
            (long)(_permitted.Count + _excluded.Count) * (1 + certificate.Names.Count + certificate.Addresses.Count + certificate.OtherNames.Count);

        /// <summary>Whether all names of the certificate are allowed.</summary>
        public bool Allows(Certificate certificate)
        {
            foreach (var name in certificate.Names)
            {
                if (!Allows(DnsName, subtree => IsUnder(name, subtree.Name), subtree => IsUnder(name, subtree.Name) || Covers(name, subtree.Name)))
                    return false;
            }

            foreach (var address in certificate.Addresses)
            {
                if (!Allows(Address, subtree => IsIn(address, subtree.Value), subtree => IsIn(address, subtree.Value)))
                    return false;
            }

            if (certificate.HasSubject && !Allows(DirectoryName, subtree => StartsWith(certificate.Subject, subtree.Value), subtree => StartsWith(certificate.Subject, subtree.Value)))
                return false;
            // Of other kinds nothing is known but that they are there.
            foreach (var tag in certificate.OtherNames)
            {
                if (Has(_permitted, tag) || Has(_excluded, tag))
                    return false;
            }

            return true;
        }

        private bool Allows(byte tag, Func<Subtree, bool> isPermitted, Func<Subtree, bool> isExcluded)
        {
            foreach (var each in _excluded)
            {
                if (each.Tag == tag && isExcluded(each))
                    return false;
            }

            var isLimited = false;
            foreach (var each in _permitted)
            {
                if (each.Tag != tag)
                    continue;
                if (isPermitted(each))
                    return true;
                isLimited = true;
            }

            return !isLimited;
        }

        private static bool Has(List<Subtree> list, byte tag)
        {
            foreach (var each in list)
            {
                if (each.Tag == tag)
                    return true;
            }

            return false;
        }

        private static bool TryRead(DerReader list, List<Subtree> into)
        {
            if (list.IsAtEnd)
                return false;
            while (!list.IsAtEnd)
            {
                // Only the base; a minimum other than 0 or a maximum may not be there.
                if (!list.TryRead(DerReader.Sequence, out var subtree) || !subtree.TryReadAny(out var tag, out var contents, out _) || !subtree.IsAtEnd)
                    return false;
                var value = contents.Bytes.ToArray();
                var name = string.Empty;
                if (tag == DnsName)
                {
                    name = ServerName.Normal(Certificate.Text(value));
                    if (name.Length != 0 && !ServerName.IsHostName(name[0] == '.' ? name.Substring(1) : name))
                        return false;
                }
                else if (tag == Address && value.Length is not (8 or 32))
                {
                    return false;
                }
                else if (tag == DirectoryName)
                {
                    if (!contents.TryRead(DerReader.Sequence, out var parts) || !contents.IsAtEnd)
                        return false;
                    value = parts.Bytes.ToArray();
                }

                into.Add(new Subtree(tag, name, value));
            }

            return true;
        }

        // The name itself or one with more parts before it. A star is a name like any other here: it stands for names under the same.
        private static bool IsUnder(string name, string root)
        {
            if (root.Length == 0 || name == root)
                return true;
            if (root[0] != '.')
                root = "." + root;
            return name.Length > root.Length && name.Substring(name.Length - root.Length) == root;
        }

        // A star that could stand for what is excluded: *.example.org where www.example.org must not be.
        private static bool Covers(string name, string root)
        {
            if (name.Length < 3 || name[0] != '*' || root.Length == 0)
                return false;
            return IsUnder(root[0] == '.' ? root.Substring(1) : root, name.Substring(1));
        }

        // An address, then a mask as long as it.
        private static bool IsIn(byte[] address, byte[] range)
        {
            if (range.Length != 2 * address.Length)
                return false;
            for (var i = 0; i < address.Length; i++)
            {
                if (((address[i] ^ range[i]) & range[address.Length + i]) != 0)
                    return false;
            }

            return true;
        }

        // The parts of a directory's name come from the most general on. The subject is with its tag, the start is without.
        private static bool StartsWith(byte[] subject, byte[] start)
        {
            var reader = new DerReader(subject);
            if (!reader.TryRead(DerReader.Sequence, out var parts))
                return false;
            var wanted = new DerReader(start);
            while (!wanted.IsAtEnd)
            {
                if (!wanted.TryReadAny(out var tag, out var first, out _) || !parts.TryRead(tag, out var second) || !AreSame(first, second))
                    return false;
            }

            return true;
        }

        // The same text may be written as another kind of string, and in other letters (RFC 5280 §7.1). For a name that is excluded a difference would let it pass.
        private static bool AreSame(DerReader first, DerReader second)
        {
            while (!first.IsAtEnd)
            {
                if (!first.TryReadAny(out var tag, out var one, out _) || !second.TryReadAny(out var otherTag, out var other, out _))
                    return false;
                if (IsText(tag) && IsText(otherTag))
                {
                    if (ServerName.Normal(Certificate.Text(one.Bytes)).Trim() != ServerName.Normal(Certificate.Text(other.Bytes)).Trim())
                        return false;
                }
                else if (tag != otherTag || !(tag is DerReader.Sequence or DerReader.Set ? AreSame(one, other) : one.Bytes.SequenceEqual(other.Bytes)))
                {
                    return false;
                }
            }

            return second.IsAtEnd;
        }

        // UTF8String, PrintableString, TeletexString and IA5String, of which nearly all names are.
        private static bool IsText(byte tag) => tag is 0x0C or 0x13 or 0x14 or 0x16;

        private sealed class Subtree
        {
            public Subtree(byte tag, string name, byte[] value)
            {
                Tag = tag;
                Name = name;
                Value = value;
            }

            public byte Tag { get; }

            public string Name { get; }

            public byte[] Value { get; }
        }
    }
}
