#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Subsystems
{
    /// <summary>What the shell and its commands do and say alike about files (#174, #228).</summary>
    internal static class FileCopy
    {
        private const int PieceBytes = 64 * 1024;

        /// <summary>All of it and on the disk, or none; false when it said why not.</summary>
        /// <param name="shown">What to call the file at <paramref name="path"/>.</param>
        /// <param name="shownTo">What to call the new one.</param>
        public static bool Run(OpenedDirectory files, string path, string to, string shown, string shownTo, Action<string> writeLine)
        {
            var status = files.OpenFile(path, FileRights.Read, FileCreation.Never, out var from);
            if (status != Status.Ok)
            {
                writeLine(status == Status.WrongType ? shown + " is a directory; only files are copied" : Describe(shown, status));
                return false;
            }

            status = files.OpenFile(to, FileRights.Write, FileCreation.Always, out var into);
            if (status != Status.Ok)
            {
                from.Close();
                writeLine(Describe(shownTo, status));
                return false;
            }

            var failed = shown;
            var bytes = new byte[PieceBytes];
            int read;
            while ((status = from.Read(bytes, out read)) == Status.Ok && read != 0)
            {
                status = into.Write(bytes.AsSpan(0, read));
                if (status == Status.Ok)
                    continue;
                failed = shownTo;
                break;
            }

            if (status == Status.Ok)
            {
                failed = shownTo;
                status = into.Flush();
            }

            from.Close();
            into.Close();
            if (status == Status.Ok)
                return true;
            writeLine(Describe(failed, status));
            if (files.Remove(to) != Status.Ok)
                writeLine("a part of the copy may be left in " + shownTo);
            return false;
        }

        /// <summary>Why something could not be done with <paramref name="path"/>.</summary>
        public static string Describe(string path, Status status) => status switch
        {
            Status.NotFound => "there is no " + path,
            Status.AlreadyExists => path + " is there already",
            Status.MissingRights => path + " may not be changed: only Package changes /System, /Apps and /EFI, and a disk can be read-only",
            Status.WrongType => path + " is not the right kind: a file where a directory is needed, or the other way round",
            Status.NotEmpty => path + " is not empty",
            Status.NoSpace => "the disk is full: " + path,
            Status.InvalidArgument => path + " cannot be used: a path has no .. and none of the characters that its disk does not allow",
            Status.DeviceRemoved => "the disk is gone: " + path,
            _ => path + " failed: status " + ((ulong)status).ToString(),
        };
    }
}
