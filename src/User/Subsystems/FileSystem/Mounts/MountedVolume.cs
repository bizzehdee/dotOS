#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>
    /// A volume and the session to its driver (#75). Only a few calls are in the driver at once, so that a slow or hung one occupies only
    /// a few of FileSystem's threads. Its nodes are released from here, by whoever is in the driver anyway.
    /// </summary>
    internal sealed class MountedVolume
    {
        /// <summary>How many calls may be in the driver or wait for it.</summary>
        public const int MaxCalls = 3;

        // What a client may be made to pay for at once, whatever the driver says.
        private const uint MostBytes = 1024 * 1024;

        // Of a format or label, which are listed.
        private const int MostCharacters = 64;

        private readonly List<ulong> _releases = new List<ulong>();
        private readonly Endpoint _session;
        private Lock _lock = new Lock();                    // around what follows and the list
        private int _calls;
        private Status _end = Status.Ok;

        /// <param name="number">Greater than that of any volume before it.</param>
        /// <param name="path">Where it is mounted, by name.</param>
        /// <param name="driver">A session to its driver, which this takes over.</param>
        public MountedVolume(ulong number, string[] path, Endpoint driver)
        {
            Number = number;
            Path = path;
            _session = driver;
            Driver = new FileSystemDriverProxy(driver);
        }

        public ulong Number { get; }

        public string[] Path { get; }

        public FileSystemDriverProxy Driver { get; }

        /// <summary>What the driver last said of it (<see cref="Describe"/>).</summary>
        public string Format { get; private set; } = string.Empty;

        public string Label { get; private set; } = string.Empty;

        public ulong TotalBytes { get; private set; }

        public ulong FreeBytes { get; private set; }

        public uint MaxBytes { get; private set; }

        public bool IsReadOnly { get; private set; }

        /// <summary>Ok while it is mounted; then why not: <see cref="Status.DeviceRemoved"/>, or <see cref="Status.PeerDied"/> with its driver.</summary>
        public Status End
        {
            get
            {
                _lock.Enter();
                var end = _end;
                _lock.Exit();
                return end;
            }
        }

        /// <summary>From now on nobody gets to the driver, for the first reason given; calls that are there go on.</summary>
        public void Finish(Status reason)
        {
            _lock.Enter();
            var isFirst = _end == Status.Ok;
            if (isFirst)
                _end = reason;
            var isIdle = isFirst && _calls == 0;
            _lock.Exit();
            if (isIdle)
                _session.Close();
        }

        public Status Describe()
        {
            var status = Driver.Describe(out var format, out var label, out var totalBytes, out var freeBytes, out var maxBytes, out var isReadOnly);
            if (status != Status.Ok)
                return status;
            if (maxBytes == 0)
                return Status.InvalidArgument;
            Format = Clip(format);
            Label = Clip(label);
            TotalBytes = totalBytes;
            FreeBytes = freeBytes;
            MaxBytes = maxBytes < MostBytes ? maxBytes : MostBytes;
            IsReadOnly = isReadOnly;
            return Status.Ok;
        }

        /// <summary>With Ok the driver may be called until <see cref="Exit"/>; <see cref="Status.WouldBlock"/> when others keep it busy.</summary>
        public Status TryEnter()
        {
            _lock.Enter();
            var status = _end != Status.Ok ? _end : _calls == MaxCalls ? Status.WouldBlock : Status.Ok;
            if (status == Status.Ok)
                _calls++;
            _lock.Exit();
            return status;
        }

        public void Exit()
        {
            while (true)
            {
                _lock.Enter();
                var last = _releases.Count - 1;
                var isDone = last < 0 || _end != Status.Ok;
                var node = isDone ? 0 : _releases[last];
                var isLast = _end != Status.Ok && _calls == 1;
                if (isDone)
                {
                    _releases.Clear();                      // with its driver or its volume the holds went too
                    _calls--;
                }
                else
                {
                    _releases.RemoveAt(last);
                }

                _lock.Exit();
                if (isLast)
                    _session.Close();
                if (isDone)
                    return;
                Driver.Release(node);
            }
        }

        /// <summary>
        /// Gives up one hold on the node: at once when nobody is in the driver, and otherwise when one of those leaves, so this never waits
        /// for others.
        /// </summary>
        public void Release(ulong node)
        {
            _lock.Enter();
            if (_end == Status.Ok)
                _releases.Add(node);
            _lock.Exit();
            // Whoever is inside looks at the list again before leaving.
            if (TryEnter() == Status.Ok)
                Exit();
        }

        private static string Clip(string text) => text.Length <= MostCharacters ? text : text.Substring(0, MostCharacters);
    }
}
