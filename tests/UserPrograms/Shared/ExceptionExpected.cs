namespace DotOS.Tests
{
    public static partial class ExceptionCheck
    {
        /// <summary>What .NET writes.</summary>
        public const string Expected = """
            nothing thrown: try; finally; end
            in the same method: try; catch one; finally; end
            three methods up: finally 1; finally 2; finally 3; out of it: from below
            by type: lowest a; lower b; any c; any another; end
            filters: first? no; second? no; the rest; first? yes; first takes 1; first? no; second? yes; second takes 2; end
            filter that throws: filter; its finally; still outer; end
            filters run before finally: filter? yes; finally; catch; end
            thrown again: once; finally; twice same; out of it: same
            thrown again from deeper: second; try; catch one; finally; out of it: first
            another out of a catch: finally; caught instead; end
            another out of a finally: inner finally; finally 1; outer finally; caught from below; end
            a catch beside does not take it: throws; out of it: from the catch
            caught in a catch: outer and inner; finally; still outer; end
            caught in a finally: in finally inner; and then outer; end
            finally and return: finally 102; 2; finally 112; 12end
            finally in loops: body 0; finally 0; finally 1; catch 2; finally 2; finally 3; end
            using: close inner; close outer; out of it: inside
            registers: 1294 3428 57075 63273 379966 177182 43972 109726 9471900; end
            floating-point registers: -5630750 -64250 -95375 -66000 -38500 9000; end
            by reference: 7 after; end
            generics: taken generic 5; taken generic s; taken lowest; out of it: generic 6
            lambdas and iteration: three after 3; 1; iteration over; end
            virtual and interface calls: virtual; end
            deep: the bottom; end
            large frame: 1124250; end
            many arguments: 59; end
            nested in each other: at 0; f0; at 1; f1; at 2; f2; at 3; f3; at 4; f4; at 5; f5; at 6; f6; out of it: 7
            inner exceptions: effect of cause, first cause; end
            null thrown: out of it: null reference
            static constructor: fails; fails; end
            array: as it should
            negative index: as it should
            span: as it should
            slice: as it should
            character: as it should
            list: as it should
            RemoveAt: as it should
            dictionary: as it should
            null key: as it should
            key twice: as it should
            cast: as it should
            unboxing: as it should
            array of strings: as it should
            checked sum: as it should
            checked conversion: as it should
            checked double: as it should
            negative length: as it should
            Parse: as it should
            Parse null: as it should
            Parse too large: as it should
            double.Parse: as it should
            bool.Parse: as it should
            format: as it should
            string.Format: as it should
            queue: as it should
            stack: as it should
            Substring: as it should
            string.Join: as it should
            p m (Parameter 'q')

            """;
    }
}
