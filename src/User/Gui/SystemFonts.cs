using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>The fonts that the system has for windows, which an app gets once.</summary>
    public static class SystemFonts
    {
        public const int UsualPixels = 14;

        private static TrueTypeFont s_sans;
        private static TrueTypeFont s_mono;

        /// <summary>The usual theme's fonts. For the thread that runs the window.</summary>
        public static Status Load(out TrueTypeFont sans, out TrueTypeFont mono)
        {
            var status = Load(FontKind.Sans, ref s_sans);
            if (status == Status.Ok)
                status = Load(FontKind.Mono, ref s_mono);
            sans = s_sans;
            mono = s_mono;
            return status;
        }

        private static Status Load(FontKind kind, ref TrueTypeFont font)
        {
            if (font != null)
                return Status.Ok;
            var status = NativeApi.Font(kind, out var file);
            return status == Status.Ok ? TrueTypeFont.Read(file, out font) : status;
        }
    }
}
