namespace DotKernel.Gui
{
    /// <summary>The colours, fonts and sizes that widgets are drawn with. Colours are 0xAARRGGBB.</summary>
    public sealed class Theme
    {
        /// <param name="text">For everything but code.</param>
        /// <param name="code">In which every character is as wide as the others.</param>
        public Theme(Font text, Font code)
        {
            Text = text;
            Code = code;
        }

        public Font Text { get; }

        public Font Code { get; }

        /// <summary>Of the window.</summary>
        public uint Background { get; set; } = 0xFFF3F4F6;

        /// <summary>Of what is typed into or chosen from.</summary>
        public uint Field { get; set; } = 0xFFFFFFFF;

        public uint Button { get; set; } = 0xFFE3E6EB;

        public uint ButtonHeld { get; set; } = 0xFFC9CED6;

        public uint Edge { get; set; } = 0xFF8A93A1;

        public uint Foreground { get; set; } = 0xFF1B1F27;

        /// <summary>What cannot be used now.</summary>
        public uint Faint { get; set; } = 0xFF6E7683;

        /// <summary>What has the focus, or is chosen.</summary>
        public uint Accent { get; set; } = 0xFF1F5FBF;

        public uint OnAccent { get; set; } = 0xFFFFFFFF;

        /// <summary>Over the window behind a dialog.</summary>
        public uint Shade { get; set; } = 0x60000000;

        /// <summary>Between things, and from an edge to what is in it.</summary>
        public int Space { get; set; } = 8;

        public int Radius { get; set; } = 4;

        public int ScrollBar { get; set; } = 12;

        public static Theme Light(Font text, Font code) => new Theme(text, code);

        public static Theme Dark(Font text, Font code) => new Theme(text, code)
        {
            Background = 0xFF20242B,
            Field = 0xFF16191E,
            Button = 0xFF343A44,
            ButtonHeld = 0xFF4A5260,
            Edge = 0xFF6C7686,
            Foreground = 0xFFE6E9EE,
            Faint = 0xFF949DAB,
            Accent = 0xFF6BA4F5,
            OnAccent = 0xFF10141A,
            Shade = 0x90000000,
        };
    }
}
