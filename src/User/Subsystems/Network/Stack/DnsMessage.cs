#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    internal enum DnsType : ushort
    {
        V4 = 1,                                             // A
        V6 = 28,                                            // AAAA
    }

    internal enum DnsAnswer
    {
        /// <summary>It answers another question, or is no answer at all: whoever sent it may have guessed.</summary>
        NotOurs,

        /// <summary>The server cannot say, or what it said is damaged.</summary>
        Useless,

        /// <summary>There is more than fits: it has to be asked for over TCP.</summary>
        CutOff,

        Addresses,

        /// <summary>There is no such name, or it has no address of that kind.</summary>
        None,
    }

    /// <summary>The messages of DNS (RFC 1035 §4). Of an answer only what follows from the question is looked at.</summary>
    internal static class DnsMessage
    {
        public const int HeaderBytes = 12;
        public const int MostQuestionBytes = HeaderBytes + DnsName.MostBytes + QuestionEndBytes;

        /// <summary>No name needs more.</summary>
        public const int MostAddresses = 16;

        private const int FlagsAt = 2;
        private const int QuestionsAt = 4;
        private const int AnswersAt = 6;
        private const int AuthoritiesAt = 8;
        private const int QuestionEndBytes = 4;
        private const int WantsRecursion = 0x0100;
        private const int IsAnswer = 0x8000;
        private const int KindMask = 0x7800;
        private const int IsCutOff = 0x0200;
        private const int ResultMask = 0xF;
        private const int NoSuchName = 3;
        private const int Internet = 1;
        private const int MostRecords = 256;
        private const int MostAliases = 8;
        private const ushort Alias = 5;                     // CNAME
        private const ushort Authority = 6;                 // SOA
        private const int AuthorityNumbers = 20;
        private const int LeastSecondsAt = 16;

        /// <returns>How long it is.</returns>
        public static int WriteQuestion(Span<byte> to, ushort number, string name, DnsType type)
        {
            to.Slice(0, HeaderBytes).Clear();
            Be.Write16(to, number);
            Be.Write16(to.Slice(FlagsAt), WantsRecursion);
            Be.Write16(to.Slice(QuestionsAt), 1);
            var at = HeaderBytes + DnsName.Write(to.Slice(HeaderBytes), name);
            Be.Write16(to.Slice(at), (int)type);
            Be.Write16(to.Slice(at + 2), Internet);
            return at + QuestionEndBytes;
        }

        /// <param name="addresses">Gets those that a program can use.</param>
        /// <param name="seconds">How long this may be believed; 0 when it does not say.</param>
        public static DnsAnswer Read(ReadOnlySpan<byte> message, ushort number, string name, DnsType type, List<IpAddress> addresses, out uint seconds)
        {
            seconds = 0;
            if (message.Length < HeaderBytes || Be.Read16(message) != number || Be.Read16(message.Slice(QuestionsAt)) != 1)
                return DnsAnswer.NotOurs;
            var flags = Be.Read16(message.Slice(FlagsAt));
            var at = HeaderBytes;
            if ((flags & IsAnswer) == 0 || (flags & KindMask) != 0 || !DnsName.TryRead(message, ref at, out var asked) || asked != name
                || message.Length - at < QuestionEndBytes || Be.Read16(message.Slice(at)) != (int)type || Be.Read16(message.Slice(at + 2)) != Internet)
                return DnsAnswer.NotOurs;
            at += QuestionEndBytes;
            if ((flags & IsCutOff) != 0)
                return DnsAnswer.CutOff;
            var result = flags & ResultMask;
            var answers = Be.Read16(message.Slice(AnswersAt));
            var authorities = Be.Read16(message.Slice(AuthoritiesAt));
            if ((result != 0 && result != NoSuchName) || answers + authorities > MostRecords)
                return DnsAnswer.Useless;

            seconds = uint.MaxValue;
            var behind = at;
            for (var i = 0; i <= MostAliases; i++)
            {
                if (!TryFollow(message, at, answers, type, ref name, addresses, ref seconds, out var isAlias, out behind))
                    return DnsAnswer.Useless;
                if (addresses.Count != 0)
                    return DnsAnswer.Addresses;
                if (!isAlias)
                    break;
            }

            return TryReadLeastTime(message, behind, authorities, out seconds) ? DnsAnswer.None : DnsAnswer.Useless;
        }

        // Takes the addresses of a name, or else the name that it is an alias of. False when a record is damaged.
        private static bool TryFollow(ReadOnlySpan<byte> message, int at, int count, DnsType type, ref string name, List<IpAddress> addresses, ref uint seconds, out bool isAlias, out int behind)
        {
            isAlias = false;
            behind = at;
            string? target = null;
            uint targetSeconds = 0;
            for (var i = 0; i < count; i++)
            {
                if (!TryReadRecord(message, ref behind, out var record))
                    return false;
                if (record.Class != Internet || record.Name != name)
                    continue;
                if (record.Type == (ushort)type)
                {
                    if (record.Length != (type == DnsType.V4 ? IpAddress.V4Bytes : IpAddress.V6Bytes))
                        return false;
                    var data = message.Slice(record.At, record.Length);
                    var address = type == DnsType.V4 ? IpAddress.ReadV4(data) : IpAddress.ReadV6(data);
                    // Not those that would lead back to this machine: a stranger could reach its own services through a program here. Nor
                    // one of IPv4 in the clothes of IPv6, which would be taken for the other.
                    if (!address.CanBeAnother || address.IsV4 != (type == DnsType.V4) || addresses.Count == MostAddresses)
                        continue;
                    addresses.Add(address);
                    seconds = Math.Min(seconds, record.Seconds);
                }
                else if (record.Type == Alias && target == null)
                {
                    var targetAt = record.At;
                    if (!DnsName.TryRead(message, ref targetAt, out target))
                        return false;
                    targetSeconds = record.Seconds;
                }
            }

            if (addresses.Count == 0 && target != null)
            {
                isAlias = true;
                name = target;
                seconds = Math.Min(seconds, targetSeconds);
            }

            return true;
        }

        // For how long it is known that there is nothing (RFC 2308 §5).
        private static bool TryReadLeastTime(ReadOnlySpan<byte> message, int at, int count, out uint seconds)
        {
            seconds = 0;
            for (var i = 0; i < count; i++)
            {
                if (!TryReadRecord(message, ref at, out var record))
                    return false;
                if (record.Type != Authority || record.Class != Internet)
                    continue;
                var numbersAt = record.At;
                if (!DnsName.TryRead(message, ref numbersAt, out _) || !DnsName.TryRead(message, ref numbersAt, out _) || record.At + record.Length - numbersAt != AuthorityNumbers)
                    return false;
                seconds = Math.Min(record.Seconds, Be.Read32(message.Slice(numbersAt + LeastSecondsAt)));
            }

            return true;
        }

        private static bool TryReadRecord(ReadOnlySpan<byte> message, ref int at, out Record record)
        {
            const int FixedBytes = 10;
            record = default;
            if (!DnsName.TryRead(message, ref at, out var name) || message.Length - at < FixedBytes)
                return false;
            var rest = message.Slice(at);
            var seconds = Be.Read32(rest.Slice(4));
            record.Name = name;
            record.Type = Be.Read16(rest);
            record.Class = Be.Read16(rest.Slice(2));
            record.Seconds = seconds > int.MaxValue ? 0 : seconds;          // RFC 2181 §8
            record.Length = Be.Read16(rest.Slice(8));
            record.At = at + FixedBytes;
            at = record.At + record.Length;
            return at <= message.Length;
        }

        private struct Record
        {
            public string? Name;
            public ushort Type;
            public ushort Class;
            public uint Seconds;
            public int At;
            public int Length;
        }
    }
}
