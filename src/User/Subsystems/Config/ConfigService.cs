using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.ConfigSubsystem
{
    /// <summary>
    /// <see cref="IConfig"/> (#60): the <see cref="ConfigStore"/> behind a lock. A section's capability is badged with its
    /// number, which is all a holder may read and change; watchers are signalled after each change.
    /// </summary>
    internal sealed class ConfigService : IConfig
    {
        private const ulong ChangedBit = 1;
        private const int MaxWatchers = 256;
        private const ulong IdleNanoseconds = 60_000_000_000;      // it is woken for each change
        private const ulong SectionMask = (1UL << 40) - 1;

        private readonly ConfigStore _store = new ConfigStore();

        // Section badges start from the boot time this instance started at (#60), so a restarted Config's sections never
        // answer to badges an earlier one minted.
        private readonly ulong _first = (Clock.MonotonicNanoseconds >> 10) & ((1UL << 38) - 1);
        private readonly Endpoint _self;
        private readonly Notification[] _watchers = new Notification[MaxWatchers];
        private readonly ulong[] _watched = new ulong[MaxWatchers];
        private readonly DiskThread _disk;

        /// <param name="files">Config's own directory (#78); none keeps everything in memory.</param>
        public ConfigService(Endpoint self, Endpoint files)
        {
            _self = self;
            if (!files.IsValid)
                return;
            var disk = new ConfigDisk(_store, Tell);
            _disk = new DiskThread(files, disk.Work, () => disk.HasWork, IdleNanoseconds);
            _disk.Start();
        }

        public Status Section(string name, string schema, out Endpoint section)
        {
            section = default;
            _store.Enter();
            var number = _store.Mint(IpcServer.CallerBadge, name ?? string.Empty, schema ?? string.Empty, out var error);
            _store.Exit();
            if (number == 0)
            {
                Debug.Print("refused a section for " + name + ": " + error);
                return Status.MissingRights;
            }

            if (!ConfigDisk.CanKeep(name))
                Debug.Print(name + " cannot have a file by that name: what is set there is forgotten when the system stops");
            _disk?.Wake();
            section = _self.ForSharing(_first + number, out var status);       // with Duplicate: a supervisor hands copies on
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(section.Handle);
            return status;
        }

        public Status Get(string key, out string value)
        {
            value = string.Empty;
            _store.Enter();
            var section = _store.Get(Number(IpcServer.CallerBadge));
            var setting = section?.Find(key ?? string.Empty);
            if (setting != null)
                value = setting.Value;
            _store.Exit();
            return section == null ? Status.MissingRights : setting == null ? Status.NotFound : Status.Ok;
        }

        public Status Set(string key, string value)
        {
            _store.Enter();
            var section = _store.Get(Number(IpcServer.CallerBadge));
            _store.Exit();
            return section == null ? Status.MissingRights : Change(section, key, value);
        }

        public Status SetFor(string section, string key, string value)
        {
            if (!MayReach(section, key))
                return Status.MissingRights;
            _store.Enter();
            var found = _store.Named(section ?? string.Empty);
            _store.Exit();
            return found == null ? Status.NotFound : Change(found, key, value);
        }

        public Status GetFor(string section, string key, out string value)
        {
            value = string.Empty;
            if (!MayReach(section, key))
                return Status.MissingRights;
            _store.Enter();
            var setting = _store.Named(section ?? string.Empty)?.Find(key ?? string.Empty);
            if (setting != null)
                value = setting.Value;
            _store.Exit();
            return setting == null ? Status.NotFound : Status.Ok;
        }

        public Status Finish(Notification done)
        {
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.SystemDelegator))
            {
                done.Close();
                return Status.MissingRights;
            }

            if (_disk == null)
            {
                done.Signal(ChangedBit);
                done.Close();
            }

            _disk?.Finish(done);
            return Status.Ok;
        }

        public Status IsLoaded(out bool isLoaded)
        {
            _store.Enter();
            var section = _store.Get(Number(IpcServer.CallerBadge));
            isLoaded = section != null && (section.IsLoaded || _disk == null || !ConfigDisk.CanKeep(section.Name));
            _store.Exit();
            return section == null ? Status.MissingRights : Status.Ok;
        }

        public Status Watch(Notification ready)
        {
            var number = Number(IpcServer.CallerBadge);
            _store.Enter();
            var section = _store.Get(number);
            var slot = -1;
            for (var i = 0; section != null && i < MaxWatchers && slot < 0; i++)
            {
                if (!_watchers[i].IsValid)
                    slot = i;
            }

            if (slot >= 0)
            {
                _watchers[slot] = ready;
                _watched[slot] = number;
            }

            _store.Exit();
            if (slot >= 0)
                return Status.Ok;
            ready.Close();
            return section == null ? Status.MissingRights : Status.QuotaExceeded;
        }

        private static bool MayReach(string section, string key) => LogBadges.Has(IpcServer.CallerBadge, LogBadges.SystemDelegator)
            || (LogBadges.Has(IpcServer.CallerBadge, LogBadges.OwnerSettings) && OwnerSettings.Has(section, key));

        // The section a badge names, 0 for none.
        private ulong Number(ulong badge)
        {
            var bits = badge & SectionMask;
            return bits <= _first ? 0 : bits - _first;
        }

        private Status Change(Section section, string key, string value)
        {
            _store.Enter();
            var set = ConfigStore.TrySet(section, key ?? string.Empty, value ?? string.Empty, out var error);
            _store.Exit();
            if (!set)
            {
                Debug.Print("refused " + section.Name + "." + key + ": " + error);
                return Status.InvalidArgument;
            }

            Tell(section);
            _disk?.Wake();
            return Status.Ok;
        }

        // Whoever watches the section.
        private void Tell(Section section)
        {
            _store.Enter();
            var number = 0UL;
            for (ulong i = 1; number == 0 && i <= (ulong)_store.Count; i++)
            {
                if (_store.Get(i) == section)
                    number = i;
            }

            for (var i = 0; i < MaxWatchers; i++)
            {
                if (_watchers[i].IsValid && _watched[i] == number && _watchers[i].Signal(ChangedBit) != Status.Ok)
                {
                    _watchers[i].Close();
                    _watchers[i] = default;
                }
            }

            _store.Exit();
        }
    }
}
