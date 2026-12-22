#nullable enable
using System;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>
    /// The conversions between integers, strings and buffers (#62), as ACPICA 20260930 does them. An integer has
    /// <paramref name="width"/> bytes: 4 when the DSDT's revision is below 2, otherwise 8. A null result means the
    /// object cannot be converted.
    /// </summary>
    internal static class AmlConvert
    {
        private const string HexDigits = "0123456789ABCDEF";

        public static bool TryInteger(AmlObject value, int width, bool isExplicit, out ulong result)
        {
            result = 0;
            switch (value)
            {
                case AmlInteger integer:
                    result = integer.Value;
                    return true;
                case AmlString text:
                    result = Parse(text.Data, isExplicit, width);
                    return true;
                case AmlBuffer buffer when buffer.Data.Length > 0:
                    for (var i = 0; i < buffer.Data.Length && i < width; i++)
                        result |= (ulong)buffer.Data[i] << (8 * i);
                    return true;
                default:
                    return false;
            }
        }

        public static AmlBuffer? ToBuffer(AmlObject value, int width)
        {
            switch (value)
            {
                case AmlBuffer buffer:
                    return buffer;
                case AmlInteger integer:
                    return new AmlBuffer(Bytes(integer.Value, width));
                case AmlString text:
                    // With its terminator, which existing tables depend on.
                    var data = new byte[text.Data.Length + 1];
                    Array.Copy(text.Data, data, text.Data.Length);
                    return new AmlBuffer(data);
                default:
                    return null;
            }
        }

        /// <summary>The implicit conversion: an integer as all its hexadecimal digits, a buffer as bytes with spaces between.</summary>
        public static AmlString? ToText(AmlObject value, int width) => value switch
        {
            AmlString text => text,
            AmlInteger integer => new AmlString(Hex(integer.Value, width * 2)),
            AmlBuffer buffer => Join(buffer.Data, ' ', hexadecimal: true),
            _ => null,
        };

        /// <summary><c>ToHexString</c>.</summary>
        public static AmlString? ToHexText(AmlObject value, int width) => value switch
        {
            AmlString text => text,
            AmlInteger integer => new AmlString("0x" + Hex(integer.Value, width * 2)),
            AmlBuffer buffer => Join(buffer.Data, ',', hexadecimal: true),
            _ => null,
        };

        /// <summary><c>ToDecimalString</c>.</summary>
        public static AmlString? ToDecimalText(AmlObject value) => value switch
        {
            AmlString text => text,
            AmlInteger integer => new AmlString(integer.Value.ToString()),
            AmlBuffer buffer => Join(buffer.Data, ',', hexadecimal: false),
            _ => null,
        };

        public static byte[] Bytes(ulong value, int count)
        {
            var bytes = new byte[count];
            for (var i = 0; i < count; i++)
                bytes[i] = (byte)(value >> (8 * i));
            return bytes;
        }

        /// <summary>The name <c>Concatenate</c> gives an object that has no value, and logs use.</summary>
        public static string TypeName(AmlType type) => type switch
        {
            AmlType.Uninitialized => "Untyped",
            AmlType.PowerResource => "Power",
            AmlType.ThermalZone => "Thermal",
            AmlType.Debug => "DebugObject",
            _ => type.ToString(),
        };

        // Hexadecimal, with or without "0x"; ToInteger alone reads decimal unless there is one. It stops at the first other
        // character, or once an integer is full.
        private static ulong Parse(byte[] text, bool isExplicit, int width)
        {
            var at = 0;
            while (at < text.Length && (text[at] == ' ' || (text[at] >= 9 && text[at] <= 13)))
                at++;
            var prefixed = at + 1 < text.Length && text[at] == '0' && (text[at + 1] == 'x' || text[at + 1] == 'X');
            if (prefixed)
                at += 2;
            var radix = isExplicit && !prefixed ? 10UL : 16UL;
            var most = width == 8 ? ulong.MaxValue : uint.MaxValue;
            ulong value = 0;
            for (; at < text.Length; at++)
            {
                var digit = Digit(text[at]);
                if (digit >= radix || value > (most - digit) / radix)
                    break;
                value = value * radix + digit;
            }

            return value;
        }

        private static ulong Digit(byte value) =>
            value >= '0' && value <= '9' ? (ulong)(value - '0')
            : value >= 'a' && value <= 'f' ? (ulong)(value - 'a' + 10)
            : value >= 'A' && value <= 'F' ? (ulong)(value - 'A' + 10)
            : ulong.MaxValue;

        private static string Hex(ulong value, int digits)
        {
            var text = new char[digits];
            for (var i = digits - 1; i >= 0; i--, value >>= 4)
                text[i] = HexDigits[(int)(value & 0xF)];
            return new string(text);
        }

        private static AmlString Join(byte[] bytes, char separator, bool hexadecimal)
        {
            var text = new System.Text.StringBuilder();
            for (var i = 0; i < bytes.Length; i++)
            {
                if (i > 0)
                    text.Append(separator);
                text.Append(hexadecimal ? "0x" + Hex(bytes[i], 2) : ((ulong)bytes[i]).ToString());
            }

            return new AmlString(text.ToString());
        }
    }
}
