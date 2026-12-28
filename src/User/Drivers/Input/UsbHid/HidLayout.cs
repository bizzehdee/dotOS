#nullable enable
using System.Collections.Generic;

namespace DotKernel.Drivers.Usb.Hid
{
    /// <summary>
    /// What a device's reports hold, from its report descriptor (#83; HID 1.11 §6.2.2). It is the device's word, and untrusted: one that breaks
    /// a rule or a limit gives no layout at all. Only what a keyboard or a pointer has is kept: a gamepad's axes are no pointer's.
    /// </summary>
    internal sealed class HidLayout
    {
        public const int MaxDescriptorBytes = 4096;
        public const int MaxReportBytes = 1024;

        private const int MaxFields = 256;
        private const int MaxUsages = 256;
        private const int MaxCollections = 32;
        private const int MaxSaved = 16;
        private const int LongItem = 0xFE;

        // The items, without the size of what follows them.
        private const int Input = 0x80;
        private const int Collection = 0xA0;
        private const int EndCollection = 0xC0;
        private const int UsagePage = 0x04;
        private const int LogicalMinimum = 0x14;
        private const int LogicalMaximum = 0x24;
        private const int ReportSize = 0x74;
        private const int ReportId = 0x84;
        private const int ReportCount = 0x94;
        private const int Push = 0xA4;
        private const int Pop = 0xB4;
        private const int Usage = 0x08;
        private const int UsageMinimum = 0x18;
        private const int UsageMaximum = 0x28;
        private const int Delimiter = 0xA8;

        private const uint ApplicationCollection = 1;
        private const uint Constant = 1;
        private const uint Variable = 2;
        private const uint Relative = 4;

        // HID 1.11 appendix B, without the lights.
        private static readonly byte[] s_bootKeyboard =
        {
            0x05, 1, 0x09, 6, 0xA1, 1, 0x75, 1, 0x95, 8, 0x05, 7, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0, 0x25, 1, 0x81, 2, 0x95, 1, 0x75, 8, 0x81, 1,
            0x95, 6, 0x75, 8, 0x15, 0, 0x26, 0xFF, 0, 0x05, 7, 0x19, 0, 0x29, 0xFF, 0x81, 0, 0xC0,
        };

        private static readonly byte[] s_bootMouse =
        {
            0x05, 1, 0x09, 2, 0xA1, 1, 0x09, 1, 0xA1, 0, 0x95, 3, 0x75, 1, 0x05, 9, 0x19, 1, 0x29, 3, 0x15, 0, 0x25, 1, 0x81, 2, 0x95, 1, 0x75, 5,
            0x81, 1, 0x75, 8, 0x95, 2, 0x05, 1, 0x09, 0x30, 0x09, 0x31, 0x15, 0x81, 0x25, 0x7F, 0x81, 6, 0xC0, 0xC0,
        };

        private readonly int[] _bits = new int[256];            // of each report so far, with its id

        private HidLayout()
        {
        }

        public List<HidField> Fields { get; } = new List<HidField>();

        /// <summary>Each report begins with its number.</summary>
        public bool HasIds { get; private set; }

        public bool HasKeys { get; private set; }

        public bool HasPointer { get; private set; }

        /// <summary>The longest report's.</summary>
        public int MaxBytes { get; private set; }

        public static HidLayout BootKeyboard => Read(s_bootKeyboard)!;

        public static HidLayout BootMouse => Read(s_bootMouse)!;

        /// <summary>How long a report is, with its id; 0 when there is no such report.</summary>
        public int BytesOf(byte report) => (_bits[report] + 7) / 8;

        public static HidLayout? Read(byte[] descriptor)
        {
            var found = new HidLayout();
            return descriptor.Length <= MaxDescriptorBytes && found.TryRead(descriptor) ? found : null;
        }

        private bool TryRead(byte[] all)
        {
            var globals = default(Globals);
            var saved = new List<Globals>();
            var wanted = new List<bool>();                      // for each open collection
            var locals = new Locals();
            for (var at = 0; at < all.Length;)
            {
                int item = all[at++];
                if (item == LongItem)
                {
                    // For later use: nothing is defined (§6.2.2.3).
                    if (at == all.Length)
                        return false;
                    at += 2 + all[at];
                    if (at > all.Length)
                        return false;
                    continue;
                }

                var bytes = (item & 3) == 3 ? 4 : item & 3;
                if (bytes > all.Length - at)
                    return false;
                uint value = 0;
                for (var i = 0; i < bytes; i++)
                    value |= (uint)all[at++] << 8 * i;
                var signed = bytes switch { 1 => (sbyte)value, 2 => (short)value, _ => (int)value };
                switch (item & ~3)
                {
                    case UsagePage:
                        globals.Page = value & 0xFFFF;
                        break;
                    case LogicalMinimum:
                        globals.Minimum = signed;
                        break;
                    case LogicalMaximum:
                        globals.Maximum = value;
                        globals.SignedMaximum = signed;
                        break;
                    case ReportSize:
                        globals.Bits = value;
                        break;
                    case ReportCount:
                        globals.Count = value;
                        break;
                    case ReportId:
                        // All reports have one or none has.
                        if (value is 0 or > 255 || (!HasIds && _bits[0] != 0))
                            return false;
                        HasIds = true;
                        globals.Report = (byte)value;
                        break;
                    case Push:
                        if (saved.Count == MaxSaved)
                            return false;
                        saved.Add(globals);
                        break;
                    case Pop:
                        if (saved.Count == 0)
                            return false;
                        globals = saved[saved.Count - 1];
                        saved.RemoveAt(saved.Count - 1);
                        break;
                    case Usage:
                    case UsageMinimum:
                    case UsageMaximum:
                    case Delimiter:
                        locals.Take(item & ~3, value, bytes == 4);
                        break;
                    case Collection:
                        if (wanted.Count == MaxCollections)
                            return false;
                        var isWanted = wanted.Count != 0 && wanted[wanted.Count - 1];
                        if (value == ApplicationCollection)
                            isWanted = locals.First(globals.Page) is HidUsage.Pointer or HidUsage.Mouse or HidUsage.Keyboard or HidUsage.Keypad;
                        wanted.Add(isWanted);
                        locals.Clear();
                        break;
                    case EndCollection:
                        if (wanted.Count == 0)
                            return false;
                        wanted.RemoveAt(wanted.Count - 1);
                        locals.Clear();
                        break;
                    case Input:
                        if (!TryAdd(globals, locals, value, wanted.Count != 0 && wanted[wanted.Count - 1]))
                            return false;
                        locals.Clear();
                        break;
                    default:
                        // What is sent to the device, and what only describes; of the first, the usages are done with.
                        if ((item & 0x0C) == 0)
                            locals.Clear();
                        break;
                }
            }

            return wanted.Count == 0;
        }

        private bool TryAdd(in Globals globals, Locals locals, uint flags, bool isWanted)
        {
            var report = globals.Report;
            if (HasIds && _bits[report] == 0)
                _bits[report] = 8;
            var at = _bits[report];
            var end = (ulong)at + (ulong)globals.Bits * globals.Count;
            if (end > MaxReportBytes * 8 || globals.Count > MaxReportBytes * 8)
                return false;
            _bits[report] = (int)end;
            MaxBytes = BytesOf(report) > MaxBytes ? BytesOf(report) : MaxBytes;
            if (!isWanted || (flags & Constant) != 0 || globals.Bits is 0 or > 32 || globals.Count == 0)
                return true;
            var usages = locals.All(globals.Page);
            if (!IsOfUse(usages))
                return true;
            if (Fields.Count == MaxFields)
                return false;
            Fields.Add(new HidField(report, at, (int)globals.Bits, (int)globals.Count, usages)
            {
                IsArray = (flags & Variable) == 0, IsRelative = (flags & Relative) != 0,
                Minimum = globals.Minimum, Maximum = globals.Minimum < 0 ? globals.SignedMaximum : globals.Maximum,
            });
            return true;
        }

        private bool IsOfUse(HidUsageRange[] usages)
        {
            var isOfUse = false;
            foreach (var range in usages)
            {
                var page = HidUsage.PageOf(range.First);
                HasKeys |= page == HidUsage.KeyPage;
                HasPointer |= Has(range, HidUsage.X) || Has(range, HidUsage.Y);
                isOfUse |= page is HidUsage.KeyPage or HidUsage.ButtonPage || Has(range, HidUsage.X) || Has(range, HidUsage.Y) || Has(range, HidUsage.Wheel)
                    || Has(range, HidUsage.Pan);
            }

            return isOfUse;
        }

        private static bool Has(HidUsageRange range, uint usage) => range.First <= usage && usage <= range.Last;

        // What holds until it is said anew (§6.2.2.7).
        private struct Globals
        {
            public uint Page;
            public long Minimum;
            public long Maximum;
            public long SignedMaximum;                          // it has a sign only when the minimum is below 0
            public uint Bits;
            public uint Count;
            public byte Report;
        }

        // What holds for the next main item only (§6.2.2.8).
        private sealed class Locals
        {
            private readonly List<HidUsageRange> _usages = new List<HidUsageRange>();
            private readonly List<bool> _haveOwnPage = new List<bool>();
            private uint _minimum;
            private uint _maximum;
            private bool _hasMinimum;
            private bool _hasMaximum;
            private bool _isOwnPage;
            private bool _isInSet;
            private bool _hasOfSet;

            public void Take(int item, uint value, bool isOwnPage)
            {
                switch (item)
                {
                    case Delimiter:
                        // Several names for one control; the first is the one that the device likes best.
                        _isInSet = value == 1;
                        _hasOfSet = false;
                        return;
                    case Usage:
                        Add(new HidUsageRange(value, value), isOwnPage);
                        return;
                    case UsageMinimum:
                        _minimum = value;
                        _hasMinimum = true;
                        break;
                    default:
                        _maximum = value;
                        _hasMaximum = true;
                        break;
                }

                _isOwnPage = isOwnPage;
                if (!_hasMinimum || !_hasMaximum)
                    return;
                _hasMinimum = _hasMaximum = false;
                if (_maximum >= _minimum && (_maximum >> 16 == _minimum >> 16))
                    Add(new HidUsageRange(_minimum, _maximum), _isOwnPage);
            }

            public uint First(uint page) => _usages.Count == 0 ? 0 : WithPage(0, page).First;

            // The page is the one that holds at the main item, also when it came after the usage.
            public HidUsageRange[] All(uint page)
            {
                var all = new HidUsageRange[_usages.Count];
                for (var i = 0; i < all.Length; i++)
                    all[i] = WithPage(i, page);
                return all;
            }

            public void Clear()
            {
                _usages.Clear();
                _haveOwnPage.Clear();
                _hasMinimum = _hasMaximum = _isInSet = _hasOfSet = false;
            }

            private void Add(HidUsageRange range, bool isOwnPage)
            {
                if (_usages.Count == MaxUsages || (_isInSet && _hasOfSet))
                    return;
                _hasOfSet = _isInSet;
                _usages.Add(range);
                _haveOwnPage.Add(isOwnPage);
            }

            private HidUsageRange WithPage(int index, uint page)
            {
                var range = _usages[index];
                return _haveOwnPage[index] ? range : new HidUsageRange(page << 16 | range.First, page << 16 | range.Last);
            }
        }
    }
}
