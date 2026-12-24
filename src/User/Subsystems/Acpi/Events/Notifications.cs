#nullable enable
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Events
{
    /// <summary>A <c>Notify</c> of the firmware's, or a press of a fixed button, which has no node but a name.</summary>
    internal readonly struct Notice
    {
        public Notice(AmlNode? node, string name, ulong value)
        {
            Node = node;
            Name = name;
            Value = value;
        }

        public AmlNode? Node { get; }

        public string Name { get; }

        public ulong Value { get; }
    }

    /// <summary>
    /// What the firmware's methods notified (#66), kept until they are done: dealing with it may run other methods. The caller
    /// holds the interpreter's gate for <see cref="Add"/>.
    /// </summary>
    internal sealed class Notifications
    {
        /// <summary>More are dropped: firmware decides how many it sends.</summary>
        public const int Most = 256;

        private readonly List<Notice> _waiting = new List<Notice>();

        public void Add(Notice notice)
        {
            if (_waiting.Count < Most)
                _waiting.Add(notice);
        }

        /// <summary>The oldest, no longer waiting.</summary>
        public bool TryTake(out Notice notice)
        {
            notice = _waiting.Count == 0 ? default : _waiting[0];
            if (_waiting.Count == 0)
                return false;
            _waiting.RemoveAt(0);
            return true;
        }
    }
}
