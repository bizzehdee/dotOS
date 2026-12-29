#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Subsystems;

namespace DotKernel.PackageSubsystem
{
    /// <summary>What Device does with a driver that is installed: <c>IDeviceManager.CheckDriver</c> and <c>UseDriver</c>.</summary>
    internal interface IDriverUser
    {
        Status Check(string name, MemoryObject archive, bool anyVersion, out string problem);

        Status Use(string name, MemoryObject archive, bool reload, out string problem);

        Status Installed(string name, out string version, out bool isPartOfSystem);
    }

    /// <summary>
    /// The drivers in <c>/System/Drivers</c> (#80, docs/toolchain.md, "Drivers on the disk"): <c>&lt;name&gt;/&lt;architecture&gt;/&lt;n&gt;.tar</c>, of
    /// which Device takes the one with the highest number that is whole and signed. So a new one needs no more than the next number, and
    /// one that a loss of power cut short does no harm. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class DriverStore
    {
        public const string Kind = "Driver";
        public const string FileEnd = ".tar";

        private const int BufferBytes = 64 * 1024;

        private readonly OpenedDirectory _drivers;
        private readonly IDriverUser _device;
        private readonly string _architecture;

        /// <param name="drivers">The capability to <c>/System/Drivers</c>.</param>
        public DriverStore(OpenedDirectory drivers, IDriverUser device, string architecture)
        {
            _drivers = drivers;
            _device = device;
            _architecture = architecture;
        }

        /// <summary>The version that is installed, also while an older one runs; <see cref="Status.NotFound"/> for none.</summary>
        public Status Installed(string name, out string version, out bool isPartOfSystem) => _device.Installed(name, out version, out isPartOfSystem);

        /// <summary>
        /// Installs the driver in <paramref name="package"/>, whose files begin at <paramref name="contents"/>. Device sees it first, so what it
        /// refuses never reaches the disk.
        /// </summary>
        /// <param name="isDeployed">Any version, and in use at once: for a developer.</param>
        public Status Install(OpenedFile package, PackageHeader header, ulong contents, bool isDeployed, out string problem)
        {
            var listed = header.Find(_architecture, PackageHeader.ProgramPath);
            if (listed == null || listed.Architecture != _architecture || listed.Length == 0)
                return Refuse(Status.NotImplemented, "it has no driver for " + _architecture, out problem);
            if (listed.Length > (ulong)IDeviceManager.MaxDriverBytes)
                return Refuse(Status.NotImplemented, "it is too large", out problem);
            problem = "the package cannot be read";
            var memory = PageBuffer.Allocate(((int)listed.Length + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out var status);
            if (memory == null)
                return status;
            status = PackageReader.Copy(package, contents + listed.Offset, listed, new byte[BufferBytes], (at, part) => memory.Write(at, part), out var hash);
            if (status == Status.Ok && hash != listed.Hash)
                status = Refuse(Status.InvalidArgument, listed.Path + " is not the file that was signed", out problem);
            if (status == Status.Ok)
                status = Offer(header.Name, memory, (int)listed.Length, isDeployed, out problem);
            memory.Close();
            return status;
        }

        private Status Offer(string name, PageBuffer content, int length, bool isDeployed, out string problem)
        {
            problem = "there is no memory for it";
            var status = Copy(content, out var archive);
            if (status == Status.Ok)
                status = Sent(_device.Check(name, archive, isDeployed, out problem), archive);
            if (status != Status.Ok)
                return status;
            problem = "the system volume could not take it";
            status = Store(name, content, length);
            if (status != Status.Ok)
                return status;
            problem = "it is stored, but there is no memory to use it before the next start";
            status = Copy(content, out archive);
            return status == Status.Ok ? Sent(_device.Use(name, archive, isDeployed, out problem), archive) : status;
        }

        // A call moves the memory, and may leave it here when it fails.
        private static Status Sent(Status status, MemoryObject archive)
        {
            if (status != Status.Ok)
                archive.Close();
            return status;
        }

        private static Status Copy(PageBuffer content, out MemoryObject copy)
        {
            copy = default;
            var pages = PageBuffer.Allocate(content.Length / PageBuffer.PageBytes, out var status);
            if (pages == null)
                return status;
            var part = new byte[BufferBytes];
            for (var at = 0; status == Status.Ok && at < content.Length; at += part.Length)
            {
                var some = new Span<byte>(part).Slice(0, content.Length - at < part.Length ? content.Length - at : part.Length);
                status = content.Read(at, some);
                if (status == Status.Ok)
                    status = pages.Write(at, some);
            }

            copy = pages.Detach();
            return Sent(status, copy);
        }

        private Status Store(string name, PageBuffer content, int length)
        {
            var directory = name + "/" + _architecture;
            var newest = 0;
            var status = Make(name);
            if (status == Status.Ok)
                status = Make(directory);
            if (status == Status.Ok)
                status = Newest(directory, out newest);
            if (status != Status.Ok)
                return status;
            var path = PathOf(directory, newest + 1);
            status = Write(path, content, length);
            if (status == Status.Ok)
                status = _drivers.Flush();
            if (status != Status.Ok)
            {
                _drivers.Remove(path);
                return status;
            }

            // The one before stays. Any other that cannot be removed is in nobody's way.
            NumberedNames.In(_drivers, directory, out var there);
            foreach (var file in there)
            {
                var number = NumberedNames.Read(file, FileEnd);
                if (number != 0 && number < newest)
                    _drivers.Remove(directory + "/" + file);
            }

            return Status.Ok;
        }

        private Status Newest(string directory, out int newest)
        {
            newest = 0;
            var status = NumberedNames.In(_drivers, directory, out var names);
            foreach (var file in names)
            {
                var number = NumberedNames.Read(file, FileEnd);
                newest = number > newest ? number : newest;
            }

            return newest == NumberedNames.Last ? Status.QuotaExceeded : status;
        }

        private Status Make(string directory)
        {
            var status = _drivers.MakeDirectory(directory);
            return status == Status.AlreadyExists ? Status.Ok : status;
        }

        private Status Write(string path, PageBuffer content, int length)
        {
            var status = _drivers.OpenFile(path, FileRights.Write, FileCreation.Always, out var file);
            if (status != Status.Ok)
                return status;
            for (var at = 0; status == Status.Ok && at < length;)
            {
                var part = new byte[length - at < BufferBytes ? length - at : BufferBytes];
                status = content.Read(at, part);
                if (status == Status.Ok)
                    status = file.Write(part);
                at += part.Length;
            }

            file.Close();
            return status;
        }

        private static string PathOf(string directory, int number) => directory + "/" + NumberedNames.Of(number) + FileEnd;

        private static Status Refuse(Status status, string why, out string problem)
        {
            problem = why;
            return status;
        }
    }
}
