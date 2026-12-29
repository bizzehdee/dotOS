#nullable enable

using System.Collections.Generic;
using System.Text;

namespace DotKernel.Tls
{
    /// <summary>Certificates as text (RFC 7468, #93).</summary>
    public static class Pem
    {
        private const string Begin = "-----BEGIN CERTIFICATE-----";
        private const string End = "-----END CERTIFICATE-----";

        /// <summary>The certificates in it, not yet read; what is around them does not count. Null when there is none, or one that is not whole.</summary>
        public static List<byte[]>? Certificates(string text)
        {
            var found = new List<byte[]>();
            int from;
            while ((from = text.IndexOf(Begin)) >= 0)
            {
                text = text.Substring(from + Begin.Length);
                var to = text.IndexOf(End);
                if (to < 0)
                    return null;
                var letters = new StringBuilder();
                for (var i = 0; i < to; i++)
                {
                    if (text[i] is not ('\n' or '\r' or ' ' or '\t'))
                        letters.Append(text[i]);
                }

                if (Crypto.Encodings.FromBase64(letters.ToString()) is not { Length: not 0 } encoded)
                    return null;
                found.Add(encoded);
                text = text.Substring(to + End.Length);
            }

            return found.Count == 0 ? null : found;
        }
    }
}
