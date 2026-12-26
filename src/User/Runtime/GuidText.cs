using System.Text;

namespace DotKernel.User.Runtime
{
    /// <summary>A GUID as text, from its bytes as a GPT and UEFI store them (#71).</summary>
    public static class GuidText
    {
        public const int Bytes = 16;

        // The first three groups are stored with their low byte first, the rest as written.
        private const string Places = "3210-54-76-89-ABCDEF";
        private const string Digits = "0123456789ABCDEF";

        public static string Of(byte[] bytes, int at)
        {
            var text = new StringBuilder();
            for (var i = 0; i < Places.Length; i++)
            {
                var place = Places[i];
                if (place == '-')
                {
                    text.Append('-');
                    continue;
                }

                var value = bytes[at + (place >= 'A' ? place - 'A' + 10 : place - '0')];
                text.Append(Digits[value >> 4]);
                text.Append(Digits[value & 15]);
            }

            return text.ToString();
        }
    }
}
