#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>A picture that an app gave (#95): the app cannot reach these pages while Display has them.</summary>
    internal sealed class WindowPicture : IPixels
    {
        private readonly PageBuffer _buffer;
        private readonly int _width;

        public WindowPicture(PageBuffer buffer, int width)
        {
            _buffer = buffer;
            _width = width;
        }

        public void CopyRow(int x, int y, Span<uint> into) => _buffer.Read((y * _width + x) * IAppDisplay.BytesPerPixel, into);
    }

    /// <summary>A window of an app (#95).</summary>
    internal sealed class Window
    {
        public Window(ulong id, AppWindows app, string title, Notification changed)
        {
            Id = id;
            App = app;
            Title = title;
            Changed = changed;
        }

        public ulong Id { get; }

        public AppWindows App { get; }

        public string Title { get; set; }

        public Notification Changed { get; }

        public WindowEvents Events { get; } = new WindowEvents();

        /// <summary>What it shows; null before the first picture, and then it is on no screen.</summary>
        public PageBuffer? Buffer { get; set; }

        public Surface? Surface { get; set; }

        /// <summary>Its last picture is not on the screen yet.</summary>
        public bool IsWaiting { get; set; }
    }

    /// <summary>One app's windows (#95).</summary>
    internal sealed class AppWindows
    {
        public AppWindows(ulong id, string name, Notification life, ulong openedAt)
        {
            Id = id;
            Name = name;
            Life = life;
            OpenedAt = openedAt;
        }

        public ulong Id { get; }

        /// <summary>From ApiNative, so that no app can say that it is another.</summary>
        public string Name { get; }

        /// <summary>Whoever gave this is gone when the app is.</summary>
        public Notification Life { get; set; }

        /// <summary>How often somebody had typed or clicked by then.</summary>
        public ulong OpenedAt { get; }

        public List<Window> Windows { get; } = new List<Window>();

        public ulong LastWindow { get; set; }

        /// <summary>Of all its buffers that Display has.</summary>
        public long Bytes { get; set; }
    }
}
