#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// What this machine's lasting IPv6 addresses are made of (<see cref="InterfaceIdentifier"/>), kept in the subsystem's Config section. It
    /// never leaves the machine, and is not logged.
    /// </summary>
    internal static class AddressSecret
    {
        public const int Bytes = 32;

        private const string Key = "address-secret";
        private const string Digits = "0123456789abcdef";

        // Config reads the disk when it can, and what is set before that counts instead of what is there.
        private const ulong WaitNanoseconds = 5 * StackState.Second;

        /// <summary>Puts the one that is kept into <paramref name="secret"/>, or else keeps the one in it, a random one.</summary>
        /// <param name="config">Null when there is none: then the addresses are others after each start.</param>
        public static void Settle(IConfig? config, byte[] secret)
        {
            if (config == null || TryRead(config, secret))
                return;
            var changed = Notification.Create(out var status);
            if (status != Status.Ok)
                return;
            var signaller = changed.ForSignalling(out status);
            var isRead = status == Status.Ok && config.Watch(signaller) == Status.Ok
                && (TryRead(config, secret) || (changed.Wait(WaitNanoseconds, out _) == Status.Ok && TryRead(config, secret)));
            signaller.Close();
            changed.Close();
            if (!isRead)
                config.Set(Key, Text(secret));
        }

        private static bool TryRead(IConfig config, byte[] secret)
        {
            if (config.Get(Key, out var text) != Status.Ok || text.Length != secret.Length * 2)
                return false;
            var read = new byte[secret.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var digit = Digits.IndexOf(text[i]);
                if (digit < 0)
                    return false;
                read[i / 2] = (byte)((read[i / 2] << 4) | digit);
            }

            for (var i = 0; i < read.Length; i++)
                secret[i] = read[i];
            return true;
        }

        private static string Text(byte[] secret)
        {
            var text = new char[secret.Length * 2];
            for (var i = 0; i < text.Length; i++)
                text[i] = Digits[(secret[i / 2] >> (i % 2 == 0 ? 4 : 0)) & 0xF];
            return new string(text);
        }
    }
}
