using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Name
{
    /// <summary>
    /// The Name subsystem's table (#48): which handle each name maps to and which badge owns it. The first registration of
    /// a name wins; only its badge may replace or remove it; badge 0 (an unbadged capability) owns nothing. At most
    /// <see cref="MaxNames"/> names, and <see cref="MaxNamesPerBadge"/> for one badge, so one client cannot fill it. Handles
    /// are only numbers here: the caller closes those this table gives back. Pure: compiled into Name and tests/Host.
    /// </summary>
    internal sealed class NameRegistry
    {
        public const int MaxNames = 256;
        public const int MaxNamesPerBadge = 32;

        private readonly string[] _names = new string[MaxNames];
        private readonly ulong[] _badges = new ulong[MaxNames];
        private readonly ulong[] _handles = new ulong[MaxNames];
        private int _count;

        public int Count => _count;

        /// <summary>
        /// Maps <paramref name="name"/> to <paramref name="handle"/> for <paramref name="badge"/>. <paramref name="replaced"/>
        /// is the handle the badge's own earlier entry had, which the caller closes; 0 when there was none.
        /// </summary>
        public Status Register(string name, ulong badge, ulong handle, out ulong replaced)
        {
            replaced = 0;
            if (badge == 0)
                return Status.MissingRights;
            if (!ServiceName.IsValid(name))
                return Status.InvalidArgument;
            var index = Find(name);
            if (index >= 0)
            {
                if (_badges[index] != badge)
                    return Status.AlreadyExists;
                replaced = _handles[index];
                _handles[index] = handle;
                return Status.Ok;
            }

            if (_count >= MaxNames || CountFor(badge) >= MaxNamesPerBadge)
                return Status.QuotaExceeded;
            _names[_count] = name;
            _badges[_count] = badge;
            _handles[_count] = handle;
            _count++;
            return Status.Ok;
        }

        /// <summary>The handle registered under <paramref name="name"/>.</summary>
        public Status Lookup(string name, out ulong handle)
        {
            handle = 0;
            if (!ServiceName.IsValid(name))
                return Status.InvalidArgument;
            var index = Find(name);
            if (index < 0)
                return Status.NotFound;
            handle = _handles[index];
            return Status.Ok;
        }

        /// <summary>Removes <paramref name="badge"/>'s entry for <paramref name="name"/>; <paramref name="removed"/> is its handle, which the caller closes.</summary>
        public Status Unregister(string name, ulong badge, out ulong removed)
        {
            removed = 0;
            if (badge == 0)
                return Status.MissingRights;
            if (!ServiceName.IsValid(name))
                return Status.InvalidArgument;
            var index = Find(name);
            if (index < 0)
                return Status.NotFound;
            if (_badges[index] != badge)
                return Status.MissingRights;
            removed = _handles[index];
            _count--;
            _names[index] = _names[_count];
            _badges[index] = _badges[_count];
            _handles[index] = _handles[_count];
            _names[_count] = string.Empty;
            return Status.Ok;
        }

        private int Find(string name)
        {
            for (var i = 0; i < _count; i++)
            {
                if (string.Equals(_names[i], name))
                    return i;
            }

            return -1;
        }

        private int CountFor(ulong badge)
        {
            var count = 0;
            for (var i = 0; i < _count; i++)
            {
                if (_badges[i] == badge)
                    count++;
            }

            return count;
        }
    }
}
