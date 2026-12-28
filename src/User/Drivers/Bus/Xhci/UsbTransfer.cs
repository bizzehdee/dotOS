#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>One transfer (#82), from when it is handed in until its result is fetched. It belongs to the controller's worker until it has ended.</summary>
    internal sealed class UsbTransfer
    {
        private UsbTransfer(UsbSession? session, ulong id, ulong generation, bool isIn, int bytes)
        {
            Session = session;
            Id = id;
            Generation = generation;
            IsIn = isIn;
            Bytes = bytes;
        }

        /// <summary>Null for one of the driver's own.</summary>
        public UsbSession? Session { get; }

        public ulong Id { get; }

        /// <summary>Which of the session's clients handed it in.</summary>
        public ulong Generation { get; }

        /// <summary>The device sends.</summary>
        public bool IsIn { get; }

        public int Bytes { get; }

        public bool IsRequest { get; private set; }

        /// <summary>The 8 bytes of a request.</summary>
        public ulong Setup { get; private set; }

        /// <summary>The client's memory, if any.</summary>
        public PageBuffer? Buffer { get; private set; }

        /// <summary>The data of the driver's own requests.</summary>
        public byte[] Data { get; private set; } = new byte[0];

        /// <summary>What the controller works with.</summary>
        public List<DmaBuffer> Pages { get; } = new List<DmaBuffer>();

        /// <summary>Its entries in the ring: where the first is, and how many.</summary>
        public ulong First { get; set; }

        public int Entries => PagesNeeded + (IsRequest ? 2 : 0);

        /// <summary>One entry each; also without data, unless it is a request.</summary>
        public int PagesNeeded => Bytes == 0 ? IsRequest ? 0 : 1 : (Bytes + DmaPages.PageBytes - 1) / DmaPages.PageBytes;

        public bool HasEnded { get; set; }

        public Status Result { get; set; }

        public int Moved { get; set; }

        /// <summary>Of a request: its data has ended early.</summary>
        public bool IsShort { get; set; }

        public static UsbTransfer OfClient(UsbSession session, ulong id, ulong generation, bool isIn, int bytes, PageBuffer? buffer) =>
            new UsbTransfer(session, id, generation, isIn, bytes) { Buffer = buffer };

        public static UsbTransfer Request(UsbSession session, ulong id, ulong generation, ulong setup, PageBuffer? buffer) =>
            new UsbTransfer(session, id, generation, UsbRequest.IsIn(setup), UsbRequest.Bytes(setup)) { Buffer = buffer, IsRequest = true, Setup = setup };

        public static UsbTransfer OwnRequest(ulong setup) =>
            new UsbTransfer(null, 0, 0, UsbRequest.IsIn(setup), UsbRequest.Bytes(setup)) { Data = new byte[UsbRequest.Bytes(setup)], IsRequest = true, Setup = setup };

        /// <summary>Between the client's memory and the controller's, a page at a time.</summary>
        public Status Copy(int page, int count, bool toDevice)
        {
            var at = page * DmaPages.PageBytes;
            var part = Pages[page].Span.Slice(0, count);
            if (Buffer != null)
                return toDevice ? Buffer.Read(at, part) : Buffer.Write(at, part);
            if (toDevice)
                Data.AsSpan(at, count).CopyTo(part);
            else
                part.CopyTo(Data.AsSpan(at, count));
            return Status.Ok;
        }
    }
}
