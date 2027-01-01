using DotOS.Abi;
using DotOS.FileSystemSubsystem;
using DotOS.Interfaces;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Persistence;

/// <summary>A system volume in memory whose writes can be cut short, and a subsystem's own directory on it (#78).</summary>
internal sealed class PersistenceHarness
{
    private readonly FileSystemHarness _files = new();
    private readonly OpenedDirectory _own;

    public PersistenceHarness(ulong role, ulong capacity = 50_000_000)
    {
        Tree = new CutTree(capacity);
        Assert.Equal(Status.Ok, SystemLayout.Make(_files.Mount(Tree), _files.Time));
        _files.Mount(new MemoryTree(50_000_000), "Volumes", "other");
        _own = _files.Directory(role);
        All = _files.Directory(ServiceRoles.Admin);
        Root = "/" + string.Join('/', SystemLayout.DirectoryOf(role)!) + "/";
    }

    public CutTree Tree { get; }

    public OpenedDirectory All { get; }

    /// <summary>The capability with a role, as Init gives it.</summary>
    public OpenedDirectory With(ulong role) => _files.Directory(role);

    public string Root { get; }

    /// <summary>In a session of its own, as the subsystem's thread does it.</summary>
    public Status Work(Func<OpenedDirectory, Status> work)
    {
        var status = _own.OpenDirectory("", FileRights.Read | FileRights.Write, out var session);
        if (status != Status.Ok)
            return status;
        status = work(session);
        session.Close();
        return status;
    }

    public byte[] Read(string name)
    {
        Assert.Equal(Status.Ok, All.OpenFile(Root + name, FileRights.Read, FileCreation.Never, out var file));
        Assert.Equal(Status.Ok, file.Length(out var length));
        var bytes = new byte[length];
        Assert.Equal(Status.Ok, file.Read(bytes, out _));
        file.Close();
        return bytes;
    }

    public void Write(string name, byte[] bytes)
    {
        Assert.Equal(Status.Ok, All.OpenFile(Root + name, FileRights.Write, FileCreation.IfMissing, out var file));
        Assert.Equal(Status.Ok, file.SetLength(0));
        Assert.Equal(Status.Ok, file.Write(bytes));
        file.Close();
    }

    public List<string> Names()
    {
        var names = new List<string>();
        Assert.Equal(Status.Ok, All.OpenDirectory(Root, FileRights.Read, out var directory));
        ulong position = 0;
        while (directory.Next(ref position, out var entry) == Status.Ok)
            names.Add(entry.Name);
        directory.Close();
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>Lets so many changes through, the last of them in part when it is a write, and no more until it is set again.</summary>
    internal sealed class CutTree(ulong capacity) : MemoryTree(capacity)
    {
        public int Left { get; set; } = int.MaxValue;

        public int Flushes { get; private set; }

        public override Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node)
        {
            node = 0;
            return Take() ? base.Create(directory, name, isDirectory, time, out node) : Status.DeviceError;
        }

        public override Status Write(ulong node, ulong offset, uint count, DotOS.Ipc.MemoryObject buffer, ulong time, out DotOS.Ipc.MemoryObject returned, out ulong writtenAt)
        {
            var isLast = Left == 1;
            returned = buffer;
            writtenAt = 0;
            if (!Take())
                return Status.DeviceError;
            var status = base.Write(node, offset, isLast ? count / 2 : count, buffer, time, out returned, out writtenAt);
            return isLast ? Status.DeviceError : status;
        }

        public override Status SetLength(ulong node, ulong length, ulong time) => Take() ? base.SetLength(node, length, time) : Status.DeviceError;

        public override Status Remove(ulong directory, string name) => Take() ? base.Remove(directory, name) : Status.DeviceError;

        public override Status Exchange(ulong directory, string name, string otherName) => Take() ? base.Exchange(directory, name, otherName) : Status.DeviceError;

        public override Status Flush()
        {
            Flushes++;
            return Take() ? base.Flush() : Status.DeviceError;
        }

        private bool Take()
        {
            if (Left == 0)
                return false;
            Left -= Left == int.MaxValue ? 0 : 1;
            return true;
        }
    }
}
