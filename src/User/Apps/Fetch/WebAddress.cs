#nullable enable
using System;

namespace DotKernel.Fetch
{
    /// <summary>An address of the web (RFC 3986, as far as <c>http</c> and <c>https</c> need it, #93).</summary>
    internal sealed class WebAddress
    {
        private const int MaxCharacters = 2048;
        private const ushort PlainPort = 80;
        private const ushort SecurePort = 443;
        private const string Plain = "http://";
        private const string Secure = "https://";

        private WebAddress(bool isSecure, string host, ushort port, string path)
        {
            IsSecure = isSecure;
            Host = host;
            Port = port;
            Path = path;
        }

        public bool IsSecure { get; }

        /// <summary>A name or an address, IPv6 without its brackets.</summary>
        public string Host { get; }

        public ushort Port { get; }

        /// <summary>From the first slash on, with what is asked.</summary>
        public string Path { get; }

        /// <summary>The host as a request has it.</summary>
        public string Authority => (Host.IndexOf(':') >= 0 ? "[" + Host + "]" : Host) + (Port == (IsSecure ? SecurePort : PlainPort) ? string.Empty : ":" + ((uint)Port).ToString());

        /// <summary>Null when it is none. Without <c>http://</c> before it, it is taken for <c>https://</c>.</summary>
        public static WebAddress? Read(string text)
        {
            if (!IsClean(text))
                return null;
            var isPlain = StartsWith(text, Plain);
            var rest = text.Substring(isPlain ? Plain.Length : StartsWith(text, Secure) ? Secure.Length : 0);
            var end = 0;
            while (end < rest.Length && rest[end] is not ('/' or '?' or '#'))
                end++;
            var host = rest.Substring(0, end);
            var path = WithoutFragment(rest.Substring(end));
            if (path.Length == 0 || path[0] != '/')
                path = "/" + path;

            // A name and password before the host would only be sent on to whoever that is.
            if (host.IndexOf('@') >= 0)
                return null;
            var isBracketed = host.Length != 0 && host[0] == '[';
            var close = isBracketed ? host.IndexOf(']') : -1;
            if (isBracketed && close < 0)
                return null;
            var after = isBracketed ? host.Substring(close + 1) : host.IndexOf(':') >= 0 ? host.Substring(host.IndexOf(':')) : string.Empty;
            var name = isBracketed ? host.Substring(1, close - 1) : host.Substring(0, host.Length - after.Length);
            var port = isPlain ? PlainPort : SecurePort;
            if (after.Length != 0 && (after[0] != ':' || !ushort.TryParse(after.Substring(1), out port) || port == 0))
                return null;
            return name.Length == 0 ? null : new WebAddress(!isPlain, name, port, path);
        }

        /// <summary>Where a server sends one on to (RFC 9110 §10.2.2). Null when that is no address, and for one that would give up encryption.</summary>
        public WebAddress? Follow(string location)
        {
            if (!IsClean(location))
                return null;
            if (StartsWith(location, Plain) || StartsWith(location, Secure))
                return Read(location) is { } other && (other.IsSecure || !IsSecure) ? other : null;
            if (location.Length >= 2 && location[0] == '/' && location[1] == '/')
                return Read((IsSecure ? "https:" : "http:") + location);
            // Anything else with a scheme, such as ftp://.
            var colon = location.IndexOf(':');
            var slash = location.IndexOf('/');
            if (colon >= 0 && (slash < 0 || colon < slash))
                return null;
            var path = location;
            if (location[0] != '/')
            {
                var end = 0;
                for (var i = 0; i < Path.Length && Path[i] != '?'; i++)
                    end = Path[i] == '/' ? i + 1 : end;
                path = Path.Substring(0, end) + location;
            }

            return new WebAddress(IsSecure, Host, Port, WithoutFragment(path));
        }

        // Nothing that would end the line of a request.
        private static bool IsClean(string text)
        {
            foreach (var each in text.AsSpan())
            {
                if (each is <= ' ' or > '~')
                    return false;
            }

            return text.Length is not 0 and <= MaxCharacters;
        }

        private static string WithoutFragment(string path)
        {
            var at = path.IndexOf('#');
            return at < 0 ? path : path.Substring(0, at);
        }

        private static bool StartsWith(string text, string scheme)
        {
            if (text.Length < scheme.Length)
                return false;
            for (var i = 0; i < scheme.Length; i++)
            {
                if ((text[i] is >= 'A' and <= 'Z' ? (char)(text[i] + 32) : text[i]) != scheme[i])
                    return false;
            }

            return true;
        }
    }
}
