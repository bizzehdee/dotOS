using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.ApiNative
{
    /// <summary>The fonts that apps can have (#96). Each app gets a copy of its own and pays for it: nothing is shared, so nobody can change what another one reads.</summary>
    internal sealed class AppFonts
    {
        private const int Kinds = 2;
        private const int PieceBytes = 32 * 1024;

        private readonly PageBuffer[] _fonts = new PageBuffer[Kinds];
        private readonly uint[] _lengths = new uint[Kinds];

        /// <summary>Once for each; both are this one's then. False leaves the memory with the caller.</summary>
        public bool Use(FontKind kind, MemoryObject memory, uint length)
        {
            if ((int)kind >= Kinds || _fonts[(int)kind] != null)
                return false;
            var font = PageBuffer.Open(memory, out _);
            if (font == null)
                return false;
            if (length == 0 || length > font.Length)
            {
                font.Detach();
                return false;
            }

            _lengths[(int)kind] = length;
            _fonts[(int)kind] = font;
            return true;
        }

        public Status Copy(FontKind kind, out MemoryObject copy, out uint length)
        {
            copy = default;
            length = 0;
            var font = (int)kind < Kinds ? _fonts[(int)kind] : null;
            if (font == null)
                return Status.NotFound;
            var to = PageBuffer.Allocate(font.Length / PageBuffer.PageBytes, out var status);
            if (to == null)
                return status;
            var piece = new byte[PieceBytes];
            for (var at = 0; at < font.Length && status == Status.Ok; at += PieceBytes)
            {
                var part = new Span<byte>(piece).Slice(0, Math.Min(PieceBytes, font.Length - at));
                status = font.Read(at, part);
                if (status == Status.Ok)
                    status = to.Write(at, part);
            }

            if (status != Status.Ok)
            {
                to.Close();
                return status;
            }

            copy = to.Detach();
            length = _lengths[(int)kind];
            return Status.Ok;
        }
    }
}
