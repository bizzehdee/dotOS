#nullable enable

using System;

namespace DotKernel.Tls
{
    /// <summary>Whom a client means to talk to (RFC 9525, #93): the name or the address that the server's certificate must have.</summary>
    public sealed class ServerName
    {
        private const int MaxNameBytes = 253;
        private const int MaxLabelBytes = 63;

        private readonly byte[] _address = Array.Empty<byte>();

        private ServerName(string name) => Name = name;

        private ServerName(byte[] address)
        {
            Name = string.Empty;
            _address = address;
        }

        /// <summary>In small letters and without a dot at its end; empty for an address.</summary>
        public string Name { get; }

        /// <summary>The name of a host, in its ASCII form. Null for what is none, and for an address written as one.</summary>
        public static ServerName? FromName(string name)
        {
            var text = Normal(name);
            if (text.Length != 0 && text[text.Length - 1] == '.')
                text = text.Substring(0, text.Length - 1);
            if (!IsHostName(text))
                return null;
            var last = text.Substring(LastDot(text) + 1);
            foreach (var each in last.AsSpan())
            {
                if (each is < '0' or > '9')
                    return new ServerName(text);
            }

            return null;                                    // 192.0.2.1: no name ends in a number
        }

        /// <param name="address">4 bytes for IPv4, 16 for IPv6; null for another length.</param>
        public static ServerName? FromAddress(ReadOnlySpan<byte> address) => address.Length is 4 or 16 ? new ServerName(address.ToArray()) : null;

        /// <summary>Whether a certificate with these is for it. A name in the certificate's subject does not count.</summary>
        internal bool IsIn(Certificate certificate)
        {
            if (_address.Length != 0)
            {
                foreach (var each in certificate.Addresses)
                {
                    if (each.AsSpan().SequenceEqual(_address))
                        return true;
                }

                return false;
            }

            foreach (var each in certificate.Names)
            {
                if (Matches(each))
                    return true;
            }

            return false;
        }

        /// <summary>The ASCII letters small.</summary>
        internal static string Normal(string text)
        {
            var letters = new char[text.Length];
            for (var i = 0; i < letters.Length; i++)
                letters[i] = text[i] is >= 'A' and <= 'Z' ? (char)(text[i] + 32) : text[i];
            return new string(letters);
        }

        /// <summary>Letters, digits, hyphens and, as some hosts have them, underscores, in parts between dots.</summary>
        internal static bool IsHostName(string text)
        {
            if (text.Length is 0 or > MaxNameBytes)
                return false;
            var length = 0;
            foreach (var each in text.AsSpan())
            {
                if (each == '.')
                {
                    if (length == 0)
                        return false;
                    length = 0;
                    continue;
                }

                if (each is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_') || ++length > MaxLabelBytes)
                    return false;
            }

            return length != 0;
        }

        // A star stands for the whole first part and nothing else, and only before two parts at the least: nobody has all of .com.
        private bool Matches(string presented)
        {
            if (presented == Name)
                return true;
            if (presented.Length < 3 || presented[0] != '*' || presented[1] != '.')
                return false;
            var rest = presented.Substring(1);
            var dot = Name.IndexOf('.');
            return dot > 0 && LastDot(rest) > 0 && IsHostName(rest.Substring(1)) && Name.Substring(dot) == rest;
        }

        private static int LastDot(string text)
        {
            var at = text.Length - 1;
            while (at >= 0 && text[at] != '.')
                at--;
            return at;
        }
    }
}
