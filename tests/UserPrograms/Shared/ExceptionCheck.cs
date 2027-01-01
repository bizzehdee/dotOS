#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace DotOS.Tests
{
    /// <summary>
    /// Exceptions in every arrangement (#120), each writing down what happens in which order. The host tests run it on .NET and the kernel tests on each architecture, and both have to
    /// write the same.
    /// </summary>
    public static partial class ExceptionCheck
    {
        private sealed class Own : Exception
        {
            public Own(string message) : base(message)
            {
            }
        }

        private class Lower : Exception
        {
            public Lower(string message) : base(message)
            {
            }
        }

        private sealed class Lowest : Lower
        {
            public Lowest(string message) : base(message)
            {
            }
        }

        private sealed class Generic<T> : Exception
        {
            public Generic(T value)
            {
                Value = value;
            }

            public T Value { get; }
        }

        private sealed class Closed : IDisposable
        {
            private readonly StringBuilder _log;
            private readonly string _name;

            public Closed(StringBuilder log, string name)
            {
                _log = log;
                _name = name;
            }

            public void Dispose() => _log.Append("close ").Append(_name).Append("; ");
        }

        public static string Run()
        {
            var log = new StringBuilder();
            Case(log, "nothing thrown", NothingThrown);
            Case(log, "in the same method", InTheSameMethod);
            Case(log, "three methods up", l => ThreeUp(l, 3));
            Case(log, "by type", ByType);
            Case(log, "filters", Filters);
            Case(log, "filter that throws", FilterThatThrows);
            Case(log, "filters run before finally", FiltersRunFirst);
            Case(log, "thrown again", ThrownAgain);
            Case(log, "thrown again from deeper", ThrownAgainFromDeeper);
            Case(log, "another out of a catch", AnotherOutOfACatch);
            Case(log, "another out of a finally", AnotherOutOfAFinally);
            Case(log, "a catch beside does not take it", CatchBeside);
            Case(log, "caught in a catch", CaughtInACatch);
            Case(log, "caught in a finally", CaughtInAFinally);
            Case(log, "finally and return", l => l.Append(FinallyAndReturn(l, false)).Append("; ").Append(FinallyAndReturn(l, true)));
            Case(log, "finally in loops", FinallyInLoops);
            Case(log, "using", Using);
            Case(log, "registers", Registers);
            Case(log, "floating-point registers", FloatRegisters);
            Case(log, "by reference", ByReference);
            Case(log, "generics", Generics);
            Case(log, "lambdas and iteration", Lambdas);
            Case(log, "virtual and interface calls", Calls);
            Case(log, "deep", l => Deep(l, 200));
            Case(log, "large frame", LargeFrame);
            Case(log, "many arguments", l => l.Append(ManyArguments(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 1.5, 2.5)));
            Case(log, "nested in each other", l => Nested(l, 6));
            Case(log, "inner exceptions", InnerExceptions);
            Case(log, "null thrown", NullThrown);
            Case(log, "static constructor", StaticConstructor);
            Library(log);
            return log.ToString();
        }

        private static void Case(StringBuilder log, string name, Action<StringBuilder> what)
        {
            log.Append(name).Append(": ");
            try
            {
                what(log);
                log.Append("end");
            }
            catch (Exception exception)
            {
                log.Append("out of it: ").Append(Describe(exception));
            }

            log.Append('\n');
        }

        private static string Describe(Exception exception) => exception switch
        {
            Own or Lower => exception.Message,
            Generic<int> number => "generic " + number.Value.ToString(),
            Generic<string> text => "generic " + text.Value,
            NullReferenceException => "null reference",
            _ => "another",
        };

        private static void NothingThrown(StringBuilder log)
        {
            try
            {
                log.Append("try; ");
            }
            catch (Exception)
            {
                log.Append("catch; ");
            }
            finally
            {
                log.Append("finally; ");
            }
        }

        private static void InTheSameMethod(StringBuilder log)
        {
            try
            {
                log.Append("try; ");
                throw new Own("one");
            }
            catch (Own exception)
            {
                log.Append("catch ").Append(exception.Message).Append("; ");
            }
            finally
            {
                log.Append("finally; ");
            }
        }

        private static void ThreeUp(StringBuilder log, int depth)
        {
            if (depth == 0)
                throw new Own("from below");
            try
            {
                ThreeUp(log, depth - 1);
                log.Append("not here; ");
            }
            catch (Lower)
            {
                log.Append("wrong type; ");
            }
            finally
            {
                log.Append("finally ").Append(depth).Append("; ");
            }

            log.Append("nor here; ");
        }

        private static void ByType(StringBuilder log)
        {
            for (var i = 0; i < 4; i++)
            {
                try
                {
                    Throw(i);
                }
                catch (Lowest exception)
                {
                    log.Append("lowest ").Append(exception.Message).Append("; ");
                }
                catch (Lower exception)
                {
                    log.Append("lower ").Append(exception.Message).Append("; ");
                }
                catch (Exception exception)
                {
                    log.Append("any ").Append(Describe(exception)).Append("; ");
                }
            }
        }

        private static void Throw(int kind)
        {
            switch (kind)
            {
                case 0: throw new Lowest("a");
                case 1: throw new Lower("b");
                case 2: throw new Own("c");
                default: throw new Exception("d");
            }
        }

        private static void Filters(StringBuilder log)
        {
            for (var i = 0; i < 3; i++)
            {
                try
                {
                    throw new Own(i.ToString());
                }
                catch (Own exception) when (Note(log, "first", exception.Message == "1"))
                {
                    log.Append("first takes ").Append(exception.Message).Append("; ");
                }
                catch (Own) when (Note(log, "second", i == 2))
                {
                    log.Append("second takes ").Append(i).Append("; ");
                }
                catch
                {
                    log.Append("the rest; ");
                }
            }
        }

        private static bool Note(StringBuilder log, string what, bool result)
        {
            log.Append(what).Append(result ? "? yes; " : "? no; ");
            return result;
        }

        private static void FilterThatThrows(StringBuilder log)
        {
            try
            {
                try
                {
                    throw new Own("outer");
                }
                catch (Own) when (ThrowInFilter(log))
                {
                    log.Append("not here; ");
                }
            }
            catch (Exception exception)
            {
                log.Append("still ").Append(Describe(exception)).Append("; ");
            }
        }

        private static bool ThrowInFilter(StringBuilder log)
        {
            try
            {
                log.Append("filter; ");
                throw new Lower("in the filter");
            }
            finally
            {
                log.Append("its finally; ");
            }
        }

        private static void FiltersRunFirst(StringBuilder log)
        {
            try
            {
                try
                {
                    throw new Own("x");
                }
                finally
                {
                    log.Append("finally; ");
                }
            }
            catch (Exception) when (Note(log, "filter", true))
            {
                log.Append("catch; ");
            }
        }

        private static void ThrownAgain(StringBuilder log)
        {
            try
            {
                try
                {
                    throw new Own("same");
                }
                catch (Own)
                {
                    log.Append("once; ");
                    throw;
                }
                finally
                {
                    log.Append("finally; ");
                }
            }
            catch (Own exception)
            {
                log.Append("twice ").Append(exception.Message).Append("; ");
                throw;
            }
        }

        private static void ThrownAgainFromDeeper(StringBuilder log)
        {
            try
            {
                throw new Own("first");
            }
            catch (Own)
            {
                // What is caught meanwhile is over when `throw;` comes.
                try
                {
                    throw new Lower("second");
                }
                catch (Lower exception)
                {
                    log.Append(exception.Message).Append("; ");
                }

                InTheSameMethod(log);
                throw;
            }
        }

        private static void AnotherOutOfACatch(StringBuilder log)
        {
            try
            {
                try
                {
                    throw new Own("first");
                }
                catch (Own)
                {
                    throw new Lower("instead");
                }
                finally
                {
                    log.Append("finally; ");
                }
            }
            catch (Lower exception)
            {
                log.Append("caught ").Append(exception.Message).Append("; ");
            }
        }

        private static void AnotherOutOfAFinally(StringBuilder log)
        {
            try
            {
                try
                {
                    try
                    {
                        throw new Own("first");
                    }
                    finally
                    {
                        log.Append("inner finally; ");
                        ThreeUp(log, 1);
                    }
                }
                finally
                {
                    log.Append("outer finally; ");
                }
            }
            catch (Own exception)
            {
                log.Append("caught ").Append(exception.Message).Append("; ");
            }
        }

        private static void CatchBeside(StringBuilder log)
        {
            try
            {
                throw new Own("first");
            }
            catch (Own)
            {
                log.Append("throws; ");
                throw new Lower("from the catch");
            }
            catch (Lower)
            {
                log.Append("not here; ");
            }
        }

        private static void CaughtInACatch(StringBuilder log)
        {
            try
            {
                throw new Own("outer");
            }
            catch (Own outer)
            {
                try
                {
                    throw new Lower("inner");
                }
                catch (Lower inner)
                {
                    log.Append(outer.Message).Append(" and ").Append(inner.Message).Append("; ");
                }
                finally
                {
                    log.Append("finally; ");
                }

                log.Append("still ").Append(outer.Message).Append("; ");
            }
        }

        private static void CaughtInAFinally(StringBuilder log)
        {
            try
            {
                try
                {
                    throw new Own("outer");
                }
                finally
                {
                    try
                    {
                        throw new Lower("inner");
                    }
                    catch (Lower inner)
                    {
                        log.Append("in finally ").Append(inner.Message).Append("; ");
                    }
                }
            }
            catch (Own outer)
            {
                log.Append("and then ").Append(outer.Message).Append("; ");
            }
        }

        private static int FinallyAndReturn(StringBuilder log, bool throws)
        {
            var value = 1;
            try
            {
                value = 2;
                if (throws)
                    throw new Own("x");
                return value;
            }
            catch (Own)
            {
                value += 10;
                return value;
            }
            finally
            {
                value += 100;
                log.Append("finally ").Append(value).Append("; ");
            }
        }

        private static void FinallyInLoops(StringBuilder log)
        {
            for (var i = 0; i < 4; i++)
            {
                try
                {
                    if (i == 1)
                        continue;
                    if (i == 2)
                        throw new Own("two");
                    if (i == 3)
                        break;
                    log.Append("body ").Append(i).Append("; ");
                }
                catch (Own)
                {
                    log.Append("catch ").Append(i).Append("; ");
                }
                finally
                {
                    log.Append("finally ").Append(i).Append("; ");
                }
            }
        }

        private static void Using(StringBuilder log)
        {
            using var outer = new Closed(log, "outer");
            using (new Closed(log, "inner"))
            {
                throw new Own("inside");
            }
        }

        // Values that the compiler would rather keep in registers, before, in and after the handlers.
        private static void Registers(StringBuilder log)
        {
            long a = log.Length, b = a * 3, c = b ^ a, d = c + b, e = d * 7, f = e - a, g = f ^ d, h = g + e, sum = 0;
            for (var i = 0; i < 20; i++)
            {
                try
                {
                    a += i;
                    b ^= a;
                    c += b;
                    d ^= c;
                    if (i % 3 == 0)
                        ThrowNumber(i);
                    e += d;
                    f ^= e;
                }
                catch (Generic<int> exception)
                {
                    g += exception.Value + a;
                    h ^= g + d;
                }
                finally
                {
                    sum += a + b + c + d + e + f + g + h;
                }
            }

            log.Append(a).Append(' ').Append(b).Append(' ').Append(c).Append(' ').Append(d).Append(' ').Append(e).Append(' ').Append(f).Append(' ').Append(g).Append(' ').Append(h).Append(' ').Append(sum)
                .Append("; ");
        }

        // Uses many registers itself, so that those of its callers have to come from the stack.
        private static long ThrowNumber(int number)
        {
            long a = number, b = a + 1, c = b * 2, d = c ^ 3, e = d + a, f = e * b, g = f - c, h = g ^ d;
            for (var i = 0; i < 10; i++)
            {
                a += h;
                b ^= a;
                c += b;
                d ^= c;
                e += d;
                f ^= e;
                g += f;
                h ^= g;
            }

            if (number >= 0)
                throw new Generic<int>(number + (int)((a ^ b ^ c ^ d ^ e ^ f ^ g ^ h) & 0xFF));
            return h;
        }

        private static void FloatRegisters(StringBuilder log)
        {
            double a = 1.5, b = 2.25, c = 3.125, d = 4, e = 5, f = 6;
            for (var i = 0; i < 12; i++)
            {
                try
                {
                    a += b * i;
                    b -= c;
                    if (i % 2 == 0)
                        ThrowFraction(a);
                    c += d;
                }
                catch (Generic<string>)
                {
                    d += e;
                    e -= f;
                    f += 0.5;
                }
            }

            log.Append((long)(a * 1000)).Append(' ').Append((long)(b * 1000)).Append(' ').Append((long)(c * 1000)).Append(' ').Append((long)(d * 1000)).Append(' ').Append((long)(e * 1000)).Append(' ')
                .Append((long)(f * 1000)).Append("; ");
        }

        private static double ThrowFraction(double value)
        {
            double a = value, b = a + 1, c = b * 2, d = c - 3, e = d + a, f = e * b;
            for (var i = 0; i < 5; i++)
            {
                a += f;
                b -= a;
                c += b;
                d -= c;
                e += d;
                f -= e;
            }

            if (a + b + c + d + e + f != 0.123)
                throw new Generic<string>("fraction");
            return a;
        }

        private static void ByReference(StringBuilder log)
        {
            var number = 1;
            var text = "before";
            try
            {
                Change(ref number, out text);
            }
            catch (Own)
            {
                log.Append(number).Append(' ').Append(text).Append("; ");
            }
        }

        private static void Change(ref int number, out string text)
        {
            number = 7;
            text = "after";
            throw new Own("changed");
        }

        private static void Generics(StringBuilder log)
        {
            log.Append(Catch<Generic<int>>(() => throw new Generic<int>(5))).Append("; ");
            log.Append(Catch<Generic<string>>(() => throw new Generic<string>("s"))).Append("; ");
            log.Append(Catch<Lower>(() => throw new Lowest("lowest"))).Append("; ");
            log.Append(Catch<Generic<string>>(() => throw new Generic<int>(6))).Append("; ");
        }

        private static string Catch<T>(Action what) where T : Exception
        {
            try
            {
                what();
                return "nothing";
            }
            catch (T exception)
            {
                return "taken " + Describe(exception);
            }
        }

        private static void Lambdas(StringBuilder log)
        {
            var count = 0;
            Action<int> check = number =>
            {
                count++;
                if (number == 3)
                    throw new Own("three");
            };
            var list = new List<int> { 1, 2, 3, 4 };
            try
            {
                foreach (var number in list)
                    check(number);
            }
            catch (Own exception)
            {
                log.Append(exception.Message).Append(" after ").Append(count).Append("; ");
            }

            foreach (var number in Numbers(log))
            {
                if (number == 2)
                    break;
                log.Append(number).Append("; ");
            }
        }

        private static IEnumerable<int> Numbers(StringBuilder log)
        {
            try
            {
                for (var i = 1; i < 5; i++)
                    yield return i;
            }
            finally
            {
                log.Append("iteration over; ");
            }
        }

        private interface IDo
        {
            void Do();
        }

        private abstract class Base : IDo
        {
            public void Do() => Act();

            protected abstract void Act();
        }

        private sealed class Thrower : Base
        {
            protected override void Act() => throw new Own("virtual");
        }

        private static void Calls(StringBuilder log)
        {
            IDo thing = new Thrower();
            try
            {
                thing.Do();
            }
            catch (Own exception)
            {
                log.Append(exception.Message).Append("; ");
            }
        }

        private static void Deep(StringBuilder log, int depth)
        {
            try
            {
                log.Append(Down(depth)).Append("; ");
            }
            catch (Own exception)
            {
                log.Append(exception.Message).Append("; ");
            }
        }

        private static int Down(int depth) => depth == 0 ? throw new Own("the bottom") : Down(depth - 1) + 1;

        private static void LargeFrame(StringBuilder log)
        {
            Span<long> numbers = stackalloc long[1500];
            for (var i = 0; i < numbers.Length; i++)
                numbers[i] = i;
            try
            {
                Span<byte> others = stackalloc byte[log.Length & 63];
                others.Clear();
                if (others.Length < 64)
                    throw new Own("large");
            }
            catch (Own)
            {
                long sum = 0;
                for (var i = 0; i < numbers.Length; i++)
                    sum += numbers[i];
                log.Append(sum).Append("; ");
            }
        }

        private static string ManyArguments(int a, int b, int c, int d, int e, int f, int g, int h, int i, int j, double k, double l)
        {
            try
            {
                throw new Generic<int>(a + b + c + d + e);
            }
            catch (Generic<int> exception)
            {
                return (exception.Value + f + g + h + i + j + (int)(k + l)).ToString() + "; ";
            }
        }

        private static void Nested(StringBuilder log, int depth)
        {
            try
            {
                if (depth == 0)
                    throw new Own("0");
                Nested(log, depth - 1);
            }
            catch (Own exception) when (exception.Message == depth.ToString())
            {
                log.Append("at ").Append(depth).Append("; ");
                throw new Own((depth + 1).ToString());
            }
            finally
            {
                log.Append('f').Append(depth).Append("; ");
            }
        }

        private static void InnerExceptions(StringBuilder log)
        {
            try
            {
                try
                {
                    throw new Own("cause");
                }
                catch (Own exception)
                {
                    throw new InvalidOperationException("effect", exception);
                }
            }
            catch (InvalidOperationException exception)
            {
                log.Append(exception.Message).Append(" of ").Append(exception.InnerException!.Message).Append(", first ").Append(exception.GetBaseException().Message).Append("; ");
            }
        }

        private static void NullThrown(StringBuilder log) => throw null!;

        private static class Broken
        {
            public static readonly int Value;

            static Broken()
            {
                Value = s_object is string text ? Fail(text) : 1;
            }

            private static int Fail(string text) => throw new Own(text);
        }

        /// <summary>Whether the exception of a static constructor came with what went wrong in it.</summary>
        public static bool SawCause { get; private set; }

        private static void StaticConstructor(StringBuilder log)
        {
            for (var i = 0; i < 2; i++)
            {
                try
                {
                    log.Append(Broken.Value);
                }
                catch (TypeInitializationException exception)
                {
                    // .NET gives the same cause again, and dotOS only the first time in a process.
                    log.Append("fails; ");
                    if (exception.InnerException is Own { Message: "a string" })
                        SawCause = true;
                }
            }
        }

        private static object? s_object = "a string";

        // The exception that each failure of the class library is.
        private static void Library(StringBuilder log)
        {
            var array = new int[3];
            var list = new List<int> { 1 };
            var dictionary = new Dictionary<string, int>();
            var zero = log.Length - log.Length;
            var large = int.MaxValue - zero;
            object[] strings = new string[1];
            Fails<IndexOutOfRangeException>(log, "array", () => array[3 + zero] = 1);
            Fails<IndexOutOfRangeException>(log, "negative index", () => array[zero - 1] = 1);
            Fails<IndexOutOfRangeException>(log, "span", () => array.AsSpan()[3 + zero] = 1);
            Fails<ArgumentOutOfRangeException>(log, "slice", () => array.AsSpan().Slice(2 + zero, 2));
            Fails<IndexOutOfRangeException>(log, "character", () => _ = "abc"[3 + zero]);
            Fails<ArgumentOutOfRangeException>(log, "list", () => _ = list[1 + zero]);
            Fails<ArgumentOutOfRangeException>(log, "RemoveAt", () => list.RemoveAt(5));
            Fails<KeyNotFoundException>(log, "dictionary", () => _ = dictionary["missing"]);
            Fails<ArgumentNullException>(log, "null key", () => dictionary[null!] = 1);
            Fails<ArgumentException>(log, "key twice", () =>
            {
                dictionary.Add("x", 1);
                dictionary.Add("x", 2);
            });
            Fails<InvalidCastException>(log, "cast", () => _ = (List<int>)s_object!);
            Fails<InvalidCastException>(log, "unboxing", () => _ = (int)s_object!);
            Fails<ArrayTypeMismatchException>(log, "array of strings", () => strings[0] = list);
            Fails<OverflowException>(log, "checked sum", () => _ = checked(large + 1));
            Fails<OverflowException>(log, "checked conversion", () => _ = checked((byte)large));
            Fails<OverflowException>(log, "checked double", () => _ = checked((int)(large * 2.0)));
            Fails<OverflowException>(log, "negative length", () => _ = new int[zero - 1]);
            Fails<FormatException>(log, "Parse", () => int.Parse("x"));
            Fails<ArgumentNullException>(log, "Parse null", () => int.Parse((string)null!));
            Fails<OverflowException>(log, "Parse too large", () => int.Parse("99999999999"));
            Fails<FormatException>(log, "double.Parse", () => double.Parse("x"));
            Fails<FormatException>(log, "bool.Parse", () => bool.Parse("maybe"));
            Fails<FormatException>(log, "format", () => _ = 1.ToString("Q"));
            Fails<FormatException>(log, "string.Format", () => _ = string.Format("{0} {1}", "one"));
            Fails<InvalidOperationException>(log, "queue", () => new Queue<int>().Dequeue());
            Fails<InvalidOperationException>(log, "stack", () => new Stack<int>().Pop());
            Fails<ArgumentOutOfRangeException>(log, "Substring", () => _ = "abc".Substring(4 + zero));
            Fails<ArgumentNullException>(log, "string.Join", () => _ = string.Join(",", (string[])null!));
            log.Append(new ArgumentNullException("p").ParamName).Append(' ').Append(new ArgumentException("m", "q").Message).Append('\n');
        }

        private static void Fails<T>(StringBuilder log, string what, Action action) where T : Exception
        {
            log.Append(what).Append(": ");
            try
            {
                action();
                log.Append("nothing thrown\n");
            }
            catch (T)
            {
                log.Append("as it should\n");
            }
            catch (Exception)
            {
                log.Append("another exception\n");
            }
        }
    }
}
