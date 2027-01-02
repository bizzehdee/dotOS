using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DotOS.Abi;
using DotOS.Crypto;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// The BCL subset (#44) in user mode: collections, strings, formatting, parsing and delegates, each against values
    /// worked out another way. <c>bcl-hash</c> prints a string's hash, so the scenario can compare two processes'.
    /// <c>exit-failure</c> and <c>exit-code</c> end their process from a second thread.
    /// </summary>
    internal static class BclTests
    {
        public static int Run()
        {
            var ok = Lists();
            ok &= Dictionaries();
            ok &= Strings();
            ok &= Formatting();
            ok &= Parsing();
            ok &= Delegates();
            ok &= SmallCollections();
            var vectors = VectorCheck.Run();
            ok &= Kernel.Check(vectors == VectorCheck.Expected, "bcl: Vector128 gives another result than .NET's");
            ok &= Kernel.Check(FloatCheck.Run() == FloatCheck.Expected, "bcl: float or double gives another result than .NET's");
            ok &= Expected.Is("bcl: statics of generic classes", GenericStaticsCheck.Run(), GenericStaticsCheck.Expected);
            ok &= Floats();
            // Only where there are instructions for it: the loops choose by that.
            ok &= Kernel.Check(System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated == (TestThreads.Machine() != TestThreads.MachineRiscV), "bcl: Vector128 is not what this machine has");
            if (ok)
                Debug.Print("bcl: lists, dictionaries, strings, formatting, parsing and delegates work");
            return ok ? 0 : 1;
        }

        // DotOS.Crypto (#108) as each architecture's compiler makes it.
        public static int Crypto()
        {
            var failure = DotOS.Tests.Crypto.CryptoVectors.FirstFailure();
            Debug.Print(failure.Length == 0 ? "crypto: every published vector is right" : $"crypto: wrong: {failure}");
            Debug.Print("crypto: " + Speeds());
            return failure.Length == 0 ? 0 : 1;
        }

        // Nothing depends on it; in an emulator it only compares them with each other.
        private static string Speeds()
        {
            const int bytes = 64 * 1024;
            var key = new byte[32];
            var data = new byte[bytes + Aead.TagBytes];
            var text = string.Empty;
            foreach (var aead in new Aead[] { ChaCha20Poly1305.Create(key)!, AesGcm.Create(key.AsSpan(0, 16))!, AesGcm.Create(key)! })
            {
                var from = Clock.MonotonicNanoseconds;
                aead.TrySeal(new byte[Aead.NonceBytes], key, data.AsSpan(0, bytes), data);
                text += (bytes * 1_000_000UL / 1024 / ((Clock.MonotonicNanoseconds - from) / 1000)).ToString() + " KiB/s, ";
            }

            var began = Clock.MonotonicNanoseconds;
            X25519.PublicKey(key);
            text += "agree " + ((Clock.MonotonicNanoseconds - began) / 1000).ToString() + " us, ";
            began = Clock.MonotonicNanoseconds;
            Ed25519.Verify(Ed25519.PublicKey(key), key, Ed25519.Sign(key, key));
            text += "Ed25519 " + ((Clock.MonotonicNanoseconds - began) / 1000).ToString() + " us, ";
            began = Clock.MonotonicNanoseconds;
            Argon2id.TryHash(key, key, 1024, 4, 1, key);
            return text + "Argon2id " + ((Clock.MonotonicNanoseconds - began) / 4_000_000).ToString() + " ms for a MiB";
        }

        public static int Hash()
        {
            var hash = "the same text in every process".GetHashCode();
            Debug.Print($"bcl-hash: {hash:X8}");
            return hash == "the same text in every process".GetHashCode() ? 0 : 1;
        }

        // A thread's unhandled failure ends the whole process with 255, though the main thread is blocked for ever.
        public static int ExitOnFailure()
        {
            Thread.Start(() =>
            {
                var empty = new Dictionary<int, int>();
                Debug.Print($"exit-failure: {empty[1]}");
            });
            uint never = 0;
            unsafe
            {
                Syscalls.FutexWait(&never, 0, 0);
            }

            return 1;
        }

        // ProcessExit from a second thread ends the process with its code while the main thread waits for ever.
        public static int ExitWithCode()
        {
            Thread.Start(() => Syscalls.ProcessExit(7));
            uint never = 0;
            unsafe
            {
                Syscalls.FutexWait(&never, 0, 0);
            }

            return 1;
        }

        private static bool Lists()
        {
            var numbers = new List<int>();
            for (var i = 0; i < 10_000; i++)
                numbers.Add(9_999 - i);
            var ok = Kernel.Check(numbers.Count == 10_000 && numbers[0] == 9_999 && numbers[9_999] == 0, "bcl: List<int> did not grow");
            numbers.Sort();
            var sorted = true;
            for (var i = 0; i < numbers.Count; i++)
                sorted &= numbers[i] == i;
            ok &= Kernel.Check(sorted, "bcl: List<int>.Sort did not sort");
            numbers.Insert(0, -1);
            numbers.RemoveAt(5);
            ok &= Kernel.Check(numbers[0] == -1 && numbers[5] == 5 && numbers.Count == 10_000 && numbers.IndexOf(4) == -1 && numbers.IndexOf(5) == 5, "bcl: List<int> insert and remove");
            ok &= Kernel.Check(numbers.RemoveAll(n => n % 2 == 0) == 4_999 && numbers.Count == 5_001, "bcl: List<int>.RemoveAll");
            long sum = 0;
            foreach (var n in numbers)
                sum += n;
            ok &= Kernel.Check(sum == 25_000_000 - 1, "bcl: List<int> enumeration");

            var words = new List<string> { "pear", "apple", "fig", "banana" };
            words.Sort((a, b) => string.CompareOrdinal(a, b));
            ok &= Kernel.Check(string.Join(",", words.ToArray()) == "apple,banana,fig,pear", "bcl: List<string> sort by Comparison");
            ok &= Kernel.Check(words.Contains("fig") && !words.Contains("kiwi") && words.Find(w => w.StartsWith("b")) == "banana", "bcl: List<string> search");

            // An array is an IEnumerable<T> and an IList<T> through the corlib's Array<T> (#47).
            IEnumerable<int> asSequence = new[] { 4, 5, 6 };
            var sequenceSum = 0;
            foreach (var n in asSequence)
                sequenceSum += n;
            IList<string> asList = new[] { "x", "y" };
            ok &= Kernel.Check(sequenceSum == 15 && asList.Count == 2 && asList[1] == "y" && asList.IndexOf("y") == 1
                && new List<string>(new[] { "a", "b" }).Count == 2, "bcl: arrays as IEnumerable<T> and IList<T>");

            var boxes = new List<Box>();
            for (var i = 0; i < 1_000; i++)
                boxes.Add(new Box(i));
            boxes.Sort((a, b) => b.Value - a.Value);
            ok &= Kernel.Check(boxes[0].Value == 999 && boxes[999].Value == 0, "bcl: List<class> sort");
            return ok;
        }

        private static bool Dictionaries()
        {
            // 50,000 random inserts and removes, checked against a mirror array.
            var map = new Dictionary<int, int>();
            var mirror = new int[4_096];
            var present = new bool[4_096];
            ulong state = 44;
            var ok = true;
            for (var step = 0; step < 50_000; step++)
            {
                state ^= state << 13;
                state ^= state >> 7;
                state ^= state << 17;
                var key = (int)(state % 4_096);
                if ((state & 0x10000) != 0)
                {
                    map[key] = step;
                    mirror[key] = step;
                    present[key] = true;
                }
                else
                {
                    ok &= map.Remove(key) == present[key];
                    present[key] = false;
                }
            }

            var expected = 0;
            for (var key = 0; key < 4_096; key++)
            {
                if (!present[key])
                    continue;
                expected++;
                ok &= map.TryGetValue(key, out var value) && value == mirror[key];
            }

            ok &= map.Count == expected;
            var enumerated = 0;
            foreach (var pair in map)
            {
                enumerated++;
                ok &= present[pair.Key] && mirror[pair.Key] == pair.Value;
            }

            ok = Kernel.Check(ok && enumerated == expected, "bcl: Dictionary<int,int> disagrees with its mirror");

            var names = new Dictionary<string, int>();
            for (var i = 0; i < 2_000; i++)
                names.Add("name-" + i.ToString(), i);
            var allFound = true;
            for (var i = 0; i < 2_000; i++)
                allFound &= names["name-" + i.ToString()] == i;
            ok &= Kernel.Check(allFound && !names.ContainsKey("name-2000") && !names.TryAdd("name-7", 0), "bcl: Dictionary<string,int>");

            var colours = new Dictionary<Colour, string> { [Colour.Red] = "red", [Colour.Blue] = "blue" };
            ok &= Kernel.Check(colours[Colour.Blue] == "blue" && !colours.ContainsKey(Colour.Green), "bcl: Dictionary with enum keys");

            var points = new Dictionary<Point, int>();
            for (var i = 0; i < 100; i++)
                points[new Point(i, -i)] = i;
            ok &= Kernel.Check(points[new Point(42, -42)] == 42 && !points.ContainsKey(new Point(42, 42)), "bcl: Dictionary with IEquatable struct keys");
            return ok;
        }

        private static bool Strings()
        {
            var text = "  Hello, World  ";
            var ok = Kernel.Check(text.Trim() == "Hello, World" && text.TrimStart().Length == 14 && text.TrimEnd().Length == 14, "bcl: Trim");
            var hello = text.Trim();
            ok &= Kernel.Check(hello.Substring(7) == "World" && hello.Substring(0, 5) == "Hello" && hello.IndexOf("World") == 7, "bcl: Substring and IndexOf");
            ok &= Kernel.Check(hello.ToUpperInvariant() == "HELLO, WORLD" && hello.ToLowerInvariant() == "hello, world", "bcl: case");
            ok &= Kernel.Check(hello.Replace("World", "There") == "Hello, There" && hello.Replace('l', 'L') == "HeLLo, WorLd", "bcl: Replace");
            var parts = "a,b,,c".Split(',');
            ok &= Kernel.Check(parts.Length == 4 && parts[2] == "" && parts[3] == "c", "bcl: Split");
            ok &= Kernel.Check(string.Equals("abc", "ABC", StringComparison.OrdinalIgnoreCase) && "abc" != "abd" && string.CompareOrdinal("a", "b") < 0, "bcl: comparisons");
            ok &= Kernel.Check("x".PadLeft(3, '.') == "..x" && "x".PadRight(3) == "x  ", "bcl: padding");
            ok &= Kernel.Check(string.Concat("a", "b", "c") == "abc" && string.IsNullOrEmpty("") && string.IsNullOrWhiteSpace(" \t"), "bcl: Concat and checks");
            ok &= Kernel.Check("same".GetHashCode() == new string("same".AsSpan()).GetHashCode(), "bcl: equal strings hash differently");

            var builder = new StringBuilder();
            builder.Append("n=").Append(42).Append(' ').Append(true).Append(' ').Append(-7L).AppendLine();
            builder.Insert(0, ">").Remove(1, 2);
            ok &= Kernel.Check(builder.ToString() == ">42 True -7\n", "bcl: StringBuilder");
            return ok;
        }

        private static bool Formatting()
        {
            var number = 255;
            var ok = Kernel.Check($"{number}|{number:X}|{number:x4}|{number,5}|{number,-5}|" == "255|FF|00ff|  255|255  |", "bcl: interpolation");
            ok &= Kernel.Check(string.Format("{0} + {1} = {2,3}; {{braces}}", 1, 2, 3) == "1 + 2 =   3; {braces}", "bcl: string.Format");
            ok &= Kernel.Check((-128).ToString() == "-128" && ulong.MaxValue.ToString() == "18446744073709551615" && ((short)-1).ToString("X") == "FFFF", "bcl: ToString");
            ok &= Kernel.Check($"{'c'}{true}{"s"}{(byte)7:D3}" == "cTrues007", "bcl: interpolation of other types");
            return ok;
        }

        private static bool Floats()
        {
            var third = 1.0 / 3;
            var ok = Kernel.Check($"{third} {third:F2} {(float)third} {-1e300:E2} {double.NaN} {0.1 + 0.2,20}" == "0.3333333333333333 0.33 0.33333334 -1.00E+300 NaN  0.30000000000000004", "bcl: an interpolated double");
            var seen = new Dictionary<double, int> { [double.NaN] = 1, [0.0] = 2, [1.5] = 3 };
            ok &= Kernel.Check(seen.TryGetValue(-double.NaN, out var nan) && nan == 1 && seen.TryGetValue(-0.0, out var zero) && zero == 2 && !seen.ContainsKey(1.25), "bcl: doubles as keys");
            var sorted = new[] { 2.5, double.NaN, -1, double.PositiveInfinity, double.NegativeInfinity, 0 };
            Array.Sort(sorted);
            ok &= Kernel.Check(double.IsNaN(sorted[0]) && double.IsNegativeInfinity(sorted[1]) && sorted[2] == -1 && sorted[4] == 2.5 && double.IsPositiveInfinity(sorted[5]), "bcl: sorted doubles");
            ok &= Kernel.Check(float.TryParse("-3.4e-5", out var small) && small == -3.4e-5f && !float.TryParse("1,x", out _), "bcl: float.TryParse");
            ok &= Kernel.Check(checked((ulong)18446744073709549568.0) == 18446744073709549568 && checked((long)-9223372036854775808.0) == long.MinValue && checked((uint)-0.9) == 0, "bcl: checked conversions at their limits");

            // Not a check: how long it takes.
            const int count = 2000;
            var began = Clock.MonotonicNanoseconds;
            var length = 0;
            for (var i = 0; i < count; i++)
                length += (third * i).ToString().Length;
            var written = Clock.MonotonicNanoseconds;
            for (var i = 0; i < count; i++)
                length += double.Parse("0.33333333333333331") < 1 ? 1 : 0;
            var read = Clock.MonotonicNanoseconds;
            Debug.Print($"bcl: a double with 16 digits is written in {(written - began) / count} ns and read in {(read - written) / count} ns" + (length == 0 ? "!" : ""));
            return ok;
        }

        private static bool Parsing()
        {
            var ok = Kernel.Check(int.TryParse(" -2147483648 ", out var smallest) && smallest == int.MinValue, "bcl: int.TryParse at the limit");
            ok &= Kernel.Check(!int.TryParse("2147483648", out _) && !int.TryParse("12x", out _) && !int.TryParse("", out _), "bcl: int.TryParse accepted bad input");
            ok &= Kernel.Check(long.Parse("9223372036854775807") == long.MaxValue && ulong.Parse("18446744073709551615") == ulong.MaxValue, "bcl: Parse");
            ok &= Kernel.Check(int.TryParse("ff", NumberStyles.HexNumber, null, out var hex) && hex == 255, "bcl: hex");
            ok &= Kernel.Check(byte.TryParse("255", out var b) && b == 255 && !byte.TryParse("256", out _) && !sbyte.TryParse("-129", out _), "bcl: narrow types");
            ok &= Kernel.Check(bool.TryParse(" true ", out var yes) && yes && !bool.TryParse("yes", out _), "bcl: bool.TryParse");
            ok &= Kernel.Check(int.TryParse("123".AsSpan(), out var fromSpan) && fromSpan == 123, "bcl: TryParse from a span");
            return ok;
        }

        private static event Action<string> Raised;

        // Several handlers in one delegate (#218).
        private static bool Events()
        {
            var heard = string.Empty;
            Action<string> first = text => heard += "1" + text;
            Action<string> second = text => heard += "2" + text;
            var ok = Kernel.Check(Raised == null, "bcl: an event has a handler from nowhere");
            Raised += first;
            Raised += second;
            Raised += first;
            Raised += null;
            Raised("a");
            ok &= Kernel.Check(heard == "1a2a1a", "bcl: the handlers of an event");
            heard = string.Empty;
            // The last one that is the same goes, and what is not there does not matter.
            Raised -= first;
            Raised -= text => heard += "3";
            Raised("b");
            ok &= Kernel.Check(heard == "1b2b", "bcl: a handler is taken from an event");
            Raised -= second;
            Raised -= first;
            ok &= Kernel.Check(Raised == null, "bcl: an event without handlers");

            // Method groups are equal when they are the same method of the same object; the last result counts.
            var list = new List<int> { 5 };
            Action<int> add = list.Add;
            add += list.Add;
            add += new List<int>().Add;
            add -= list.Add;
            add(6);
            ok &= Kernel.Check(list.Count == 2, "bcl: a method of an object is taken from an event");
            Func<int> last = () => 1;
            last += () => 2;
            last += () => 3;
            Func<int> both = last;
            last += both;
            ok &= Kernel.Check(last() == 3 && (last - both)() == 3 && last - last == null, "bcl: delegates combined with others");
            Collected();
            ok &= Kernel.Check(both() == 3 && !both.Equals(last) && both.Equals(last - both), "bcl: combined delegates after a collection");
            return ok;
        }

        private static void Collected()
        {
            for (var i = 0; i < 2000; i++)
            {
                var garbage = new byte[4096];
                garbage[i] = 1;
            }
        }

        private static bool Delegates()
        {
            var captured = 10;
            Func<int, int> add = x => x + captured;
            captured = 20;
            var ok = Kernel.Check(add(1) == 21, "bcl: a closure did not see its variable");
            Func<int, int, int, int, int> four = (a, b, c, d) => a * 1000 + b * 100 + c * 10 + d;
            ok &= Kernel.Check(four(1, 2, 3, 4) == 1234, "bcl: Func of four");
            var total = 0;
            Action<int> accumulate = n => total += n;
            for (var i = 1; i <= 10; i++)
                accumulate(i);
            ok &= Kernel.Check(total == 55, "bcl: Action");
            ok &= Kernel.Check(Twice("ab", s => s + s) == "abababab" && Twice(3, n => n * n) == 81, "bcl: lambdas in a generic method");
            ok &= Kernel.Check(Wrap<string>("q")() == "q" && Wrap(5)() == 5, "bcl: a closure in shared generic code");
            Predicate<int> even = IsEven;
            ok &= Kernel.Check(even(4) && !even(3), "bcl: a method group");
            return ok & Events();
        }

        private static bool SmallCollections()
        {
            var set = new HashSet<string>();
            var ok = Kernel.Check(set.Add("a") && !set.Add("a") && set.Add("b") && set.Count == 2 && set.Contains("b") && set.Remove("a") && !set.Contains("a"), "bcl: HashSet");
            var queue = new Queue<int>();
            for (var i = 0; i < 100; i++)
                queue.Enqueue(i);
            for (var i = 0; i < 50; i++)
                queue.Dequeue();
            for (var i = 100; i < 150; i++)
                queue.Enqueue(i);
            ok &= Kernel.Check(queue.Count == 100 && queue.Peek() == 50 && queue.TryDequeue(out var head) && head == 50, "bcl: Queue");
            var stack = new Stack<string>();
            stack.Push("x");
            stack.Push("y");
            ok &= Kernel.Check(stack.Pop() == "y" && stack.Peek() == "x" && stack.TryPop(out _) && !stack.TryPop(out _), "bcl: Stack");
            return ok;
        }

        private static T Twice<T>(T value, Func<T, T> step) => step(step(value));

        private static Func<T> Wrap<T>(T value) => () => value;

        private static bool IsEven(int n) => n % 2 == 0;

        private enum Colour
        {
            Red,
            Green,
            Blue,
        }

        private readonly struct Point : IEquatable<Point>
        {
            public Point(int x, int y)
            {
                X = x;
                Y = y;
            }

            public int X { get; }

            public int Y { get; }

            public bool Equals(Point other) => X == other.X && Y == other.Y;

            public override bool Equals(object obj) => obj is Point other && Equals(other);

            public override int GetHashCode() => X * 31 + Y;
        }

        private sealed class Box
        {
            public Box(int value) => Value = value;

            public int Value { get; }
        }
    }
}
