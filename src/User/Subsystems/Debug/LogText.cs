#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.DebugSubsystem
{
    /// <summary>
    /// The system's log as <c>dk logs</c> gets it (#207): a line for each event, <c>number|time|level|component|message</c>, in pieces that follow on each other. A piece begins
    /// at a byte of an event's line, so that whoever reads asks for the next one with what the last one said, and a repeated question has the same answer.
    /// </summary>
    internal static class LogText
    {
        private const int MostBytes = 2048;
        private const string Separator = "|";

        /// <summary>From byte <paramref name="offset"/> of event <paramref name="number"/> on. Both are then where the next piece begins. Empty when nothing new is there.</summary>
        public static Status Read(IDebugTarget target, ref ulong number, ref ulong offset, out byte[] piece)
        {
            var text = new ByteText();
            var status = Status.Ok;
            while (text.Length < MostBytes)
            {
                status = target.LogEvent(number, out var found, out var component, out var level, out var time, out var message);
                if (status != Status.Ok)
                    break;
                // That one was dropped in the meantime, and this is the oldest: what was sent of it ends here.
                if (found != number && offset != 0)
                    text.EndLine();
                if (found != number)
                    offset = 0;
                number = found;
                var line = new ByteText().Add(found + Separator + time + Separator + (ulong)level + Separator + component + Separator).Add(message).EndLine().Bytes;
                if (offset > (ulong)line.Length)
                    offset = (ulong)line.Length;
                var left = line.Slice((int)offset);
                // Only one that is longer than a whole piece is divided. So the first part of it has everything before its message, also when the rest is dropped.
                if (left.Length > MostBytes - text.Length && text.Length != 0)
                    break;
                if (left.Length > MostBytes)
                {
                    text.AddMade(left.Slice(0, MostBytes));
                    offset += MostBytes;
                    break;
                }

                text.AddMade(left);
                number++;
                offset = 0;
            }

            piece = text.ToArray();
            return status == Status.NotFound ? Status.Ok : status;
        }
    }
}
