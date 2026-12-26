#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Subsystems;
using DotKernel.User.Runtime;

namespace DotKernel.ConfigSubsystem
{
    /// <summary>
    /// The overrides of the <see cref="ConfigStore"/>'s sections on disk (#78), each section's in <see cref="TwoCopies"/> of its own. For one thread
    /// alone, which does not hold the store while it waits. Pure: tested on the host.
    /// </summary>
    internal sealed class ConfigDisk
    {
        private readonly ConfigStore _store;
        private readonly Action<Section> _changed;
        private readonly Dictionary<string, TwoCopies> _files = new Dictionary<string, TwoCopies>();

        /// <param name="changed">Told, without the store, of each section that has other values since it was read.</param>
        public ConfigDisk(ConfigStore store, Action<Section> changed)
        {
            _store = store;
            _changed = changed;
        }

        public bool HasWork => Next() != null;

        /// <summary>Reads what was not read yet and writes what is not on disk, until there is nothing left or something fails.</summary>
        public Status Work(OpenedDirectory directory)
        {
            while (Next() is { } section)
            {
                var status = section.IsLoaded ? Save(directory, section) : Load(directory, section);
                if (status != Status.Ok)
                    return status;
            }

            return Status.Ok;
        }

        /// <summary>
        /// Whether a section can have a file: FAT ignores case and has short names such as <c>A~1</c>, so only names that cannot be taken for
        /// another's (as <c>AppDirectory</c> has it for apps).
        /// </summary>
        public static bool CanKeep(string section)
        {
            for (var i = 0; i < section.Length; i++)
            {
                var c = section[i];
                if (!(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_' or '.'))
                    return false;
            }

            return true;
        }

        private Section? Next()
        {
            Section? found = null;
            _store.Enter();
            for (var i = 1; found == null && i <= _store.Count; i++)
            {
                var section = _store.Get((ulong)(uint)i)!;
                if ((!section.IsLoaded || section.IsChanged) && CanKeep(section.Name))
                    found = section;
            }

            _store.Exit();
            return found;
        }

        private Status Load(OpenedDirectory directory, Section section)
        {
            var files = new TwoCopies(section.Name);
            var status = files.Load(directory, out var content, out var isDamaged);
            if (status != Status.Ok)
                return status;
            if (isDamaged)
                Debug.Print("the settings of " + section.Name + " on disk are damaged: its defaults count");
            _files[section.Name] = files;
            _store.Enter();
            var isOther = section.Load(content);
            _store.Exit();
            if (isOther)
                _changed(section);
            return Status.Ok;
        }

        private Status Save(OpenedDirectory directory, Section section)
        {
            _store.Enter();
            var overrides = section.Overrides();
            section.IsChanged = false;
            _store.Exit();
            var status = _files[section.Name].Save(directory, overrides);
            if (status == Status.Ok)
                return status;
            _store.Enter();
            section.IsChanged = true;
            _store.Exit();
            return status;
        }
    }
}
