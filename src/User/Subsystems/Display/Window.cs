#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.DisplaySubsystem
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
        public Window(ulong id, ulong number, AppWindows app, string title, WindowKind kind, Notification changed)
        {
            Id = id;
            Number = number;
            App = app;
            Title = title;
            Kind = kind;
            Changed = changed;
        }

        public ulong Id { get; }

        /// <summary>Among those of all apps, for the desktop.</summary>
        public ulong Number { get; }

        public WindowKind Kind { get; }

        public bool HasFrame => Kind is WindowKind.Fixed or WindowKind.Resizable;

        public AppWindows App { get; }

        public string Title { get; set; }

        /// <summary>For the system's file dialog (#186): who had the keys, and gets them back.</summary>
        public Window? OpenedOver { get; set; }

        public Notification Changed { get; }

        public WindowEvents Events { get; } = new WindowEvents();

        /// <summary>What it shows; null before the first picture, and then it is on no screen.</summary>
        public PageBuffer? Buffer { get; set; }

        public Surface? Surface { get; set; }

        /// <summary>What <see cref="Surface"/> shows; there when that is.</summary>
        public Frame? Frame { get; set; }

        /// <summary>When it had the keys last.</summary>
        public ulong LastUsed { get; set; }

        public bool IsMinimized { get; set; }

        public bool IsMaximized { get; set; }

        /// <summary>Where it was before it was maximized, and how large its picture.</summary>
        public Area Restored { get; set; }

        /// <summary>The size that was asked for last.</summary>
        public int WantedWidth { get; set; }

        public int WantedHeight { get; set; }

        /// <summary>That side stays where it is when the size changes, as the other one was pulled.</summary>
        public bool KeepsRight { get; set; }

        public bool KeepsBottom { get; set; }

        /// <summary>How often <see cref="Desktop.Sweep"/> has come since it was asked to close and did not hear it; -1 when it was not or did.</summary>
        public int SweepsDeaf { get; set; } = -1;

        /// <summary>Its last picture is not on the screen yet.</summary>
        public bool IsWaiting { get; set; }

        /// <summary>It is by now, and the app was not told.</summary>
        public bool IsShown { get; set; }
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
        public ulong OpenedAt { get; set; }

        public List<Window> Windows { get; } = new List<Window>();

        public ulong LastWindow { get; set; }

        /// <summary>Of all its buffers that Display has.</summary>
        public long Bytes { get; set; }
    }
}
