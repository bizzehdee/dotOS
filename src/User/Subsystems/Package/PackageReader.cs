#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;

namespace DotKernel.PackageSubsystem
{
    /// <summary>Takes the next bytes of a file in a package, which begin at <paramref name="at"/> in it.</summary>
    internal delegate Status PartTaker(int at, byte[] part);

    /// <summary>
    /// Reads a <c>.dkpkg</c> (#78). It may be on a disk that somebody else writes to, so nothing that was read once is read again. Pure: tested on the
    /// host.
    /// </summary>
    internal static class PackageReader
    {
        /// <summary>The header, once the key's signature over it holds and the file is as long as it says; otherwise why not.</summary>
        public static Status Open(OpenedFile package, P384PublicKey key, out PackageHeader? header, out ulong contents, out string problem)
        {
            header = null;
            contents = 0;
            problem = "the package cannot be read";
            var prefix = new byte[PackageHeader.PrefixBytes];
            var status = package.Length(out var length);
            package.Seek(0);
            var read = 0;
            if (status == Status.Ok)
                status = package.Read(prefix, out read);
            if (status != Status.Ok)
                return status;
            if (read != prefix.Length || !PackageHeader.TryReadPrefix(prefix, out var textBytes))
                return Refuse(Status.InvalidArgument, "it is not a package", out problem);
            var text = new byte[textBytes];
            status = package.Read(text, out read);
            if (status != Status.Ok)
                return status;
            if (read != textBytes)
                return Refuse(Status.InvalidArgument, "it ends too early", out problem);
            header = PackageHeader.Read(text, key, out problem);
            if (header == null)
                return Status.MissingRights;
            contents = (ulong)(PackageHeader.PrefixBytes + textBytes);
            if (length == contents + header.ContentBytes)
                return Status.Ok;
            header = null;
            return Refuse(Status.InvalidArgument, "it is not as long as it says", out problem);
        }

        /// <summary>One file, which begins at <paramref name="start"/>, in parts; <paramref name="hash"/> is of what was passed on.</summary>
        public static Status Copy(OpenedFile package, ulong start, PackageFile file, byte[] buffer, PartTaker take, out string hash)
        {
            var hasher = Sha512Hasher.ForSha384();
            package.Seek(start);
            var status = Status.Ok;
            var at = 0;
            while (status == Status.Ok && (ulong)at < file.Length)
            {
                var left = file.Length - (ulong)at;
                var part = left < (ulong)buffer.Length ? new byte[(int)left] : buffer;
                status = package.Read(part, out var read);
                if (status == Status.Ok && read != part.Length)
                    status = Status.InvalidArgument;
                if (status == Status.Ok)
                    status = take(at, part);
                hasher.Append(part);
                at += part.Length;
            }

            hash = Encodings.ToHex(hasher.Finish());
            return status;
        }

        private static Status Refuse(Status status, string why, out string problem)
        {
            problem = why;
            return status;
        }
    }
}
