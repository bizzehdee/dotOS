#nullable enable
using System;

namespace DotOS.DisplaySubsystem
{
    /// <summary>What of a window is at a place (#97). The edges can be together, at a corner.</summary>
    [Flags]
    internal enum FramePart : byte
    {
        Content = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        Edges = Left | Right | Top | Bottom,
        Title = 16,
        Minimize = 32,
        Maximize = 64,
        Close = 128,
    }

    /// <summary>
    /// A window with what Display draws around it (#97): the name of the app, which no app can choose, the title that it did choose, the buttons, and the edges. A part of
    /// the desktop has nothing around it. Pure: tested on the host.
    /// </summary>
    internal sealed class Frame : IPixels
    {
        public const int EdgeWidth = 4;
        public const int TitleHeight = 28;
        public const int ButtonWidth = 32;

        private const int Corner = 16;                      // that far along an edge the next one is pulled too
        private const int GlyphSize = 10;
        private const int TextLeft = EdgeWidth + 8;
        private const int TextTop = (TitleHeight - Font.Height) / 2;
        private const int NameToTitle = 2;                  // characters

        private const uint ActivePaper = 0xFF24486E;
        private const uint ActiveName = 0xFFFFFFFF;
        private const uint ActiveTitle = 0xFFC4D4E4;
        private const uint RestingPaper = 0xFF3C4248;
        private const uint RestingName = 0xFFB8BEC4;
        private const uint RestingTitle = 0xFF949AA0;

        private readonly string _name;
        private readonly bool _isBare;
        private readonly bool _canResize;

        public Frame(string name, IPixels content, int width, int height, bool isBare, bool canResize)
        {
            _name = name;
            Content = content;
            ContentWidth = width;
            ContentHeight = height;
            _isBare = isBare;
            _canResize = canResize;
        }

        public IPixels Content { get; private set; }

        public int ContentWidth { get; private set; }

        public int ContentHeight { get; private set; }

        public string Title { get; set; } = string.Empty;

        /// <summary>Whether the keys go to it.</summary>
        public bool IsActive { get; set; }

        /// <summary>Where the content is in it.</summary>
        public int Left => _isBare ? 0 : EdgeWidth;

        public int Top => _isBare ? 0 : TitleHeight;

        public int Width => ContentWidth + 2 * Left;

        public int Height => ContentHeight + Top + Left;

        public void Show(IPixels content, int width, int height)
        {
            Content = content;
            ContentWidth = width;
            ContentHeight = height;
        }

        /// <summary>What is at a place that is within it.</summary>
        public FramePart At(int x, int y)
        {
            if (x >= Left && x < Left + ContentWidth && y >= Top && y < Top + ContentHeight)
                return FramePart.Content;
            if (_canResize)
            {
                var edges = (x < EdgeWidth ? FramePart.Left : x >= Width - EdgeWidth ? FramePart.Right : 0)
                    | (y < EdgeWidth ? FramePart.Top : y >= Height - EdgeWidth ? FramePart.Bottom : 0);
                if ((edges & (FramePart.Top | FramePart.Bottom)) != 0)
                    edges |= x < Corner ? FramePart.Left : x >= Width - Corner ? FramePart.Right : 0;
                if ((edges & (FramePart.Left | FramePart.Right)) != 0)
                    edges |= y < Corner ? FramePart.Top : y >= Height - Corner ? FramePart.Bottom : 0;
                if (edges != 0)
                    return edges;
            }

            var button = y < TitleHeight ? ButtonAt(x) : -1;
            return button < 0 ? FramePart.Title : PartOf(button);
        }

        public void CopyRow(int x, int y, Span<uint> into)
        {
            var row = y - Top;
            if (row >= 0 && row < ContentHeight)
            {
                var from = Math.Max(x, Left);
                var to = Math.Min(x + into.Length, Left + ContentWidth);
                if (to - from != into.Length)
                    into.Fill(Paper);
                if (to > from)
                    Content.CopyRow(from - Left, row, into.Slice(from - x, to - from));
                return;
            }

            into.Fill(Paper);
            if (row >= 0)
                return;
            WriteText(x, y, into);
            for (var i = 0; i < into.Length; i++)
            {
                var button = ButtonAt(x + i);
                if (button >= 0)
                    into[i] = IsGlyph(PartOf(button), x + i - ButtonLeft(button) - (ButtonWidth - GlyphSize) / 2, y - (TitleHeight - GlyphSize) / 2) ? NameInk : Paper;
            }
        }

        private uint Paper => IsActive ? ActivePaper : RestingPaper;

        private uint NameInk => IsActive ? ActiveName : RestingName;

        // From the right: close, maximize when that can be, minimize.
        private int Buttons => _canResize ? 3 : 2;

        private int ButtonLeft(int button) => Width - EdgeWidth - (button + 1) * ButtonWidth;

        private int ButtonAt(int x)
        {
            var fromRight = Width - EdgeWidth - 1 - x;
            return fromRight >= 0 && fromRight < Buttons * ButtonWidth ? fromRight / ButtonWidth : -1;
        }

        private FramePart PartOf(int button) => button == 0 ? FramePart.Close : button == 1 && _canResize ? FramePart.Maximize : FramePart.Minimize;

        private static bool IsGlyph(FramePart part, int x, int y)
        {
            const int last = GlyphSize - 1;
            if (x < 0 || y < 0 || x > last || y > last)
                return false;
            return part switch
            {
                FramePart.Close => x - y is >= -1 and <= 1 || last - x - y is >= -1 and <= 1,
                FramePart.Maximize => x == 0 || x == last || y <= 1 || y == last,
                _ => y >= last - 1,
            };
        }

        private void WriteText(int x, int y, Span<uint> into)
        {
            var row = y - TextTop;
            if (row < 0 || row >= Font.Height)
                return;
            // A name as long as the title bar leaves no room for a title, and never the other way round.
            var end = Math.Min(x + into.Length, ButtonLeft(Buttons - 1));
            for (var at = Math.Max(x, TextLeft); at < end; at++)
            {
                var cell = (at - TextLeft) / Font.Width;
                var isName = cell < _name.Length;
                var character = isName ? _name[cell] : cell - _name.Length - NameToTitle is var i && i >= 0 && i < Title.Length ? Title[i] : ' ';
                if ((Font.Rows[Font.Offset(character) + row] >> (Font.Width - 1 - (at - TextLeft) % Font.Width) & 1) != 0)
                    into[at - x] = isName ? NameInk : IsActive ? ActiveTitle : RestingTitle;
            }
        }
    }
}
