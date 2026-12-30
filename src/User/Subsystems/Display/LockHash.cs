#nullable enable
using System;
using DotOS.Crypto;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// How a PIN or password is kept (#98): <c>argon2id KiB passes lanes salt tag</c>, the last two in hexadecimal. The costs are with it, so they can go up later. Those of a new
    /// one are half the memory of RFC 9106's second recommended option (section 4) and twice its passes: Display's memory is set aside all the time, and with 64 MiB a machine
    /// with 1 GiB had no room left for drivers and apps. Pure: tested on the host.
    /// </summary>
    internal static class LockHash
    {
        public const int Kibibytes = 32 * 1024;
        public const int SaltBytes = 16;

        private const string Name = "argon2id";
        private const int Passes = 6;
        private const int Lanes = 4;
        private const int TagBytes = 32;
        private const int MostPasses = 16;
        private const int MostLanes = 16;

        /// <summary>Null when it cannot be computed.</summary>
        public static string? Make(char[] typed, byte[] salt, int kibibytes = Kibibytes)
        {
            var tag = Compute(typed, salt, kibibytes, Passes, Lanes);
            return tag == null ? null : Name + " " + kibibytes.ToString() + " " + Passes.ToString() + " " + Lanes.ToString() + " " + Encodings.ToHex(salt) + " " + Encodings.ToHex(tag);
        }

        /// <summary>Whether it is the one that was kept. Never when <paramref name="kept"/> is not one of these.</summary>
        public static bool Matches(char[] typed, string kept)
        {
            var parts = kept.Split(' ');
            if (parts.Length != 6 || parts[0] != Name || !int.TryParse(parts[1], out var kibibytes) || !int.TryParse(parts[2], out var passes) || !int.TryParse(parts[3], out var lanes)
                || kibibytes > Kibibytes || passes > MostPasses || lanes > MostLanes)
                return false;
            var salt = FromHex(parts[4]);
            var expected = FromHex(parts[5]);
            if (salt == null || expected == null || expected.Length != TagBytes)
                return false;
            var tag = Compute(typed, salt, kibibytes, passes, lanes);
            return tag != null && ConstantTime.AreEqual(tag, expected);
        }

        private static byte[]? Compute(char[] typed, byte[] salt, int kibibytes, int passes, int lanes)
        {
            // Two bytes for each: no keymap has characters beyond those.
            var bytes = new byte[typed.Length * 2];
            for (var i = 0; i < typed.Length; i++)
            {
                bytes[2 * i] = (byte)typed[i];
                bytes[2 * i + 1] = (byte)(typed[i] >> 8);
            }

            var tag = new byte[TagBytes];
            var isMade = Argon2id.TryHash(bytes, salt, kibibytes, passes, lanes, tag);
            Array.Clear(bytes, 0, bytes.Length);
            return isMade ? tag : null;
        }

        private static byte[]? FromHex(string text)
        {
            if (text.Length % 2 != 0)
                return null;
            var bytes = new byte[text.Length / 2];
            for (var i = 0; i < text.Length; i++)
            {
                var digit = text[i] is >= '0' and <= '9' ? text[i] - '0' : text[i] is >= 'a' and <= 'f' ? text[i] - 'a' + 10 : -1;
                if (digit < 0)
                    return null;
                bytes[i / 2] = (byte)(bytes[i / 2] << 4 | digit);
            }

            return bytes;
        }
    }
}
