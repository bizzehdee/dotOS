#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Hardware;
using DotKernel.Interfaces;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>A display's memory (#94), as its driver handed it over. It is only written, never read.</summary>
    internal sealed class Framebuffer : IScreen
    {
        private const uint MaxDimension = 16384;

        private readonly RegisterWindow _memory;
        private readonly PixelFormat _format;
        private readonly ulong _start;
        private readonly ulong _pitch;
        private readonly byte[] _converted;

        private Framebuffer(RegisterWindow memory, PixelFormat format, ulong start, uint width, uint height, uint pitch)
        {
            _memory = memory;
            _format = format;
            _start = start;
            _pitch = pitch;
            Width = (int)width;
            Height = (int)height;
            _converted = new byte[format.IsOurs ? 0 : Width * format.BytesPerPixel];
        }

        public int Width { get; }

        public int Height { get; }

        /// <summary>Its driver ended or took it back.</summary>
        public bool IsGone => _memory.IsGone;

        /// <summary>Null, with the reason, when it is not one that can be shown. What the driver says is checked: it need not be ours.</summary>
        /// <param name="maxPixels">What there is memory for.</param>
        public static Framebuffer? Open(DisplayDeviceProxy device, ulong maxPixels, out string problem)
        {
            problem = "its driver does not answer";
            if (device.Geometry(out var width, out var height, out var pitch, out var bitsPerPixel) != Status.Ok
                || device.Colours(out var redSize, out var redShift, out var greenSize, out var greenShift, out var blueSize, out var blueShift) != Status.Ok)
                return null;
            var format = PixelFormat.Create(bitsPerPixel, redSize, redShift, greenSize, greenShift, blueSize, blueShift);
            problem = "a format or size that cannot be shown";
            if (format == null || width == 0 || height == 0 || width > MaxDimension || height > MaxDimension || (ulong)width * height > maxPixels
                || pitch < (ulong)width * (uint)format.BytesPerPixel)
                return null;
            var status = device.Take(out var region, out var start);
            problem = "its memory was not given: " + ((ulong)status).ToString();
            if (status != Status.Ok)
                return null;
            var memory = RegisterWindow.Map(new MmioRegion(region.Handle), true, out status);
            problem = "its memory could not be mapped: " + ((ulong)status).ToString();
            if (memory == null)
            {
                region.Close();
                return null;
            }

            problem = "its memory is smaller than it says";
            if (start <= memory.Length && (ulong)pitch * height <= memory.Length - start)
                return new Framebuffer(memory, format, start, width, height, pitch);
            memory.Close();
            return null;
        }

        public void WriteRow(int x, int y, ReadOnlySpan<uint> pixels)
        {
            // Its driver can end while a picture is on its way. One row is as little as can be lost to that.
            if (_memory.IsGone)
                return;
            var at = _start + (ulong)y * _pitch + (ulong)(x * _format.BytesPerPixel);
            if (_format.IsOurs)
            {
                _memory.Write(at, pixels);
                return;
            }

            var converted = _converted.AsSpan(0, pixels.Length * _format.BytesPerPixel);
            _format.Convert(pixels, converted);
            _memory.Write(at, converted);
        }

        public void Close() => _memory.Close();
    }
}
