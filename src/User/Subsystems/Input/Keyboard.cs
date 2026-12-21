using DotKernel.Interfaces;

namespace DotKernel.InputSubsystem
{
    /// <summary>
    /// The merged keyboard state (#56): which modifiers are held, across every source, and the Caps Lock and Num Lock toggles,
    /// which flip on each press. Not thread-safe: the Input service holds its lock.
    /// </summary>
    internal sealed class Keyboard
    {
        private int _shift;
        private int _control;
        private int _alt;
        private int _altGr;
        private int _gui;
        private bool _capsLock;
        private bool _numLock;

        public Modifiers Modifiers =>
            (_shift > 0 ? Modifiers.Shift : 0) | (_control > 0 ? Modifiers.Control : 0) | (_alt > 0 ? Modifiers.Alt : 0)
            | (_altGr > 0 ? Modifiers.AltGr : 0) | (_gui > 0 ? Modifiers.Gui : 0)
            | (_capsLock ? Modifiers.CapsLock : 0) | (_numLock ? Modifiers.NumLock : 0);

        /// <summary>Takes a key going down or up into the state; true when it is a modifier or lock key.</summary>
        public bool Apply(KeyCode code, bool down)
        {
            var step = down ? 1 : -1;
            switch (code)
            {
                case KeyCode.LeftShift or KeyCode.RightShift:
                    _shift = Held(_shift, step);
                    return true;
                case KeyCode.LeftControl or KeyCode.RightControl:
                    _control = Held(_control, step);
                    return true;
                case KeyCode.LeftAlt:
                    _alt = Held(_alt, step);
                    return true;
                case KeyCode.RightAlt:
                    _altGr = Held(_altGr, step);
                    return true;
                case KeyCode.LeftGui or KeyCode.RightGui:
                    _gui = Held(_gui, step);
                    return true;
                case KeyCode.CapsLock:
                    if (down)
                        _capsLock = !_capsLock;
                    return true;
                case KeyCode.NumLock:
                    if (down)
                        _numLock = !_numLock;
                    return true;
                default:
                    return false;
            }
        }

        // Two sources can hold the same modifier; a key up without its down never goes below none.
        private static int Held(int count, int step) => count + step < 0 ? 0 : count + step;
    }
}
