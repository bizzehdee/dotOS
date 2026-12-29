namespace DotKernel.Tests.Analyzers.Tls;

/// <summary>Spoils bytes as chance has it, mostly a little (#93).</summary>
internal static class Damage
{
    public static byte[] Any(Random random, byte[] good)
    {
        var bytes = good.ToList();
        for (var times = random.Next(1, 4); times > 0 && bytes.Count != 0; times--)
        {
            var at = random.Next(bytes.Count);
            switch (random.Next(6))
            {
                case 0:
                    bytes[at] ^= (byte)(1 << random.Next(8));
                    break;
                case 1:
                    bytes[at] = (byte)random.Next(256);
                    break;
                case 2:
                    bytes.RemoveRange(at, random.Next(1, Math.Min(20, bytes.Count - at) + 1));
                    break;
                case 3:
                    bytes.InsertRange(at, Enumerable.Range(0, random.Next(1, 20)).Select(_ => (byte)random.Next(256)));
                    break;
                case 4:
                    bytes[at] = new byte[] { 0, 1, 0x7F, 0x80, 0x81, 0x82, 0x84, 0xFF }[random.Next(8)];
                    break;
                default:
                    var from = random.Next(bytes.Count);
                    bytes.InsertRange(at, bytes.GetRange(from, random.Next(1, Math.Min(60, bytes.Count - from) + 1)));
                    break;
            }
        }

        return [.. bytes];
    }
}
