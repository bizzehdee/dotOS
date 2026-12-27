using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.DeviceSubsystem
{
    /// <summary>A driver that was accepted, with its archive in memory of Device's own.</summary>
    internal delegate void DriverFound(IndexedDriver driver, ProgramArchive archive, bool reload);

    /// <summary>
    /// The one thread of Device that waits for FileSystem (#80), whose drivers Device runs: so nothing that serves them may wait for it. It reads the
    /// drivers on the disk once the system volume is there, and then each that is to be loaded again.
    /// </summary>
    internal sealed class DiskDrivers
    {
        private const int BufferBytes = 64 * 1024;
        private const ulong AskedBit = 1;
        private const int ShortWaits = 150;
        private const ulong ShortWaitMilliseconds = 200;
        private const ulong LongWaitMilliseconds = 5000;

        private readonly DriverDisk _disk;
        private readonly P384PublicKey _key;
        private readonly Func<string, bool> _isBoot;
        private readonly DriverFound _found;
        private readonly Action<string> _missing;
        private readonly Action<string> _audit;
        private readonly Notification _wake;
        private readonly List<string> _asked = new List<string>();
        private Lock _lock = new Lock();
        private int _isRead;

        /// <param name="isBoot">Whether the initrd has a driver of that name.</param>
        /// <param name="missing">Told of one that was to be loaded again and is not on the disk.</param>
        public DiskDrivers(Endpoint files, P384PublicKey key, Func<string, bool> isBoot, DriverFound found, Action<string> missing, Action<string> audit)
        {
            _disk = new DriverDisk(new OpenedDirectory(files), Platform.Architecture);
            _key = key;
            _isBoot = isBoot;
            _found = found;
            _missing = missing;
            _audit = audit;
            _wake = Notification.Create(out _);
        }

        /// <summary>Whether all that is on the disk is known.</summary>
        public bool IsRead => System.Threading.Volatile.Read(ref _isRead) != 0;

        public void Start() => Thread.Start(Run);

        /// <summary>Reads it again and has it loaded again.</summary>
        public void Reload(string name)
        {
            _lock.Enter();
            _asked.Add(name);
            _lock.Exit();
            _wake.Signal(AskedBit);
        }

        /// <summary>
        /// Looks at the driver in <paramref name="memory"/>, which was moved here, so nobody else can change it. Null when it may be used, and then
        /// <paramref name="archive"/> has it.
        /// </summary>
        public string Open(string name, MemoryObject memory, out IndexedDriver driver, out ProgramArchive archive)
        {
            driver = null;
            archive = ProgramArchive.Open(memory, out _);
            if (archive == null)
            {
                memory.Close();
                return "there is no room for it";
            }

            var refusal = archive.Bytes > (ulong)IDeviceManager.MaxDriverBytes ? "it is too large" : _isBoot(name) ? "the system brings its own " + name : Packages.Refusal(archive, name, _key, out driver);
            if (refusal == null)
                return null;
            archive.Close();
            archive = null;
            return refusal;
        }

        private void Run()
        {
            for (var tries = 0; _disk.ReadAll((name, file, length) => Take(name, file, length, reload: false)) != Status.Ok; tries++)
                Thread.Sleep(tries < ShortWaits ? ShortWaitMilliseconds : LongWaitMilliseconds);
            System.Threading.Volatile.Write(ref _isRead, 1);
            Debug.Print("the drivers on the disk are known");
            while (_wake.Wait(out _) == Status.Ok)
            {
                while (TryNext(out var name))
                {
                    if (_disk.Read(name, (found, file, length) => Take(found, file, length, reload: true)) != Status.Ok)
                        _missing(name);
                }
            }
        }

        private bool TryNext(out string name)
        {
            _lock.Enter();
            name = _asked.Count == 0 ? null : _asked[0];
            if (name != null)
                _asked.RemoveAt(0);
            _lock.Exit();
            return name != null;
        }

        private string Take(string name, OpenedFile file, int length, bool reload)
        {
            IndexedDriver driver = null;
            ProgramArchive archive = null;
            var refusal = Load(file, length, out var memory);
            if (refusal == null)
                refusal = Open(name, memory, out driver, out archive);
            if (refusal == null)
            {
                _found(driver, archive, reload);
                return null;
            }

            _audit("refused the driver " + name + " on the disk: " + refusal);
            return refusal;
        }

        private static string Load(OpenedFile file, int length, out MemoryObject memory)
        {
            memory = default;
            var pages = PageBuffer.Allocate((length + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out var status);
            if (pages == null)
                return "there is no room for it";
            var buffer = new byte[BufferBytes];
            for (var at = 0; status == Status.Ok && at < length;)
            {
                var part = new Span<byte>(buffer).Slice(0, length - at < BufferBytes ? length - at : BufferBytes);
                status = file.Read(part, out var read);
                if (status == Status.Ok && read != part.Length)
                    status = Status.InvalidArgument;
                if (status == Status.Ok)
                    status = pages.Write(at, part);
                at += part.Length;
            }

            memory = pages.Detach();
            if (status == Status.Ok)
                return null;
            memory.Close();
            return "it cannot be read";
        }
    }
}
