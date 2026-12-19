using DotKernel.Abi;

namespace DotKernel.ApiNative
{
    /// <summary>
    /// The apps ApiNative has started (#49): each one's program name, its badge on ApiNative's endpoint (also its id,
    /// minted from <see cref="FirstBadge"/> upwards and never reused), and, once it has ended, its exit code. At most
    /// <see cref="MaxApps"/> at once; an entry goes when its exit status is taken. Not thread-safe: ApiNative holds a lock
    /// around it. Pure: compiled into ApiNative and tests/Host.
    /// </summary>
    internal sealed class AppTable
    {
        public const int MaxApps = 16;
        public const ulong FirstBadge = 1UL << 32;

        private readonly string[] _names = new string[MaxApps];
        private readonly ulong[] _badges = new ulong[MaxApps];
        private readonly bool[] _ended = new bool[MaxApps];
        private readonly ulong[] _codes = new ulong[MaxApps];
        private ulong _nextBadge = FirstBadge;

        /// <summary>A slot for a new app called <paramref name="name"/>, and its badge; -1 when the table is full.</summary>
        public int TryAdd(string name, out ulong badge)
        {
            badge = 0;
            for (var slot = 0; slot < MaxApps; slot++)
            {
                if (_badges[slot] != 0)
                    continue;
                badge = _nextBadge++;
                _names[slot] = name;
                _badges[slot] = badge;
                _ended[slot] = false;
                _codes[slot] = 0;
                return slot;
            }

            return -1;
        }

        /// <summary>Frees a slot whose app never started.</summary>
        public void Remove(int slot)
        {
            _badges[slot] = 0;
            _names[slot] = string.Empty;
        }

        public void MarkEnded(int slot, ulong code)
        {
            _codes[slot] = code;
            _ended[slot] = true;
        }

        /// <summary>The program name of the app with <paramref name="badge"/>; <see cref="Status.NotFound"/> for any other caller.</summary>
        public Status NameOf(ulong badge, out string name)
        {
            var slot = Find(badge);
            name = slot < 0 ? string.Empty : _names[slot];
            return slot < 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>How the app ended, forgetting it; <see cref="Status.WouldBlock"/> while it runs, <see cref="Status.NotFound"/> for no such app.</summary>
        public Status TakeExitStatus(ulong badge, out ulong code)
        {
            code = 0;
            var slot = Find(badge);
            if (slot < 0)
                return Status.NotFound;
            if (!_ended[slot])
                return Status.WouldBlock;
            code = _codes[slot];
            Remove(slot);
            return Status.Ok;
        }

        private int Find(ulong badge)
        {
            if (badge == 0)
                return -1;
            for (var slot = 0; slot < MaxApps; slot++)
            {
                if (_badges[slot] == badge)
                    return slot;
            }

            return -1;
        }
    }
}
