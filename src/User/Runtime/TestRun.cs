#nullable enable
using System;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// The tests of a program that <c>dk test</c> starts (#208): <see cref="Run"/> for each, then <see cref="Finish"/>, whose line is the only thing that counts as a pass.
    /// So a program that ends early, hangs or crashes never does.
    /// </summary>
    public sealed class TestRun
    {
        private readonly Action<string> _print;
        private int _passed;
        private int _failed;

        public TestRun() : this(Debug.Print)
        {
        }

        /// <param name="print">Gets each line, in place of the debug log.</param>
        public TestRun(Action<string> print) => _print = print;

        /// <summary>Runs <paramref name="test"/>, which fails when it throws, as <see cref="Check"/> does.</summary>
        public void Run(string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                _failed++;
                _print("test failed: " + name + ": " + e.Message);
                return;
            }

            _passed++;
            _print("test passed: " + name);
        }

        /// <summary>Ends the test it is called in, unless <paramref name="isTrue"/>; <paramref name="what"/> says what did not hold.</summary>
        public static void Check(bool isTrue, string what)
        {
            if (!isTrue)
                throw new TestFailedException(what);
        }

        /// <summary>Says how many passed and failed. What it gives is for <c>Main</c> to return: 0 when at least one passed and none failed.</summary>
        public int Finish()
        {
            _print("tests: " + _passed.ToString() + " passed, " + _failed.ToString() + " failed");
            return _passed != 0 && _failed == 0 ? 0 : 1;
        }
    }

    /// <summary>What <see cref="TestRun.Check"/> throws.</summary>
    public sealed class TestFailedException : Exception
    {
        public TestFailedException(string message) : base(message)
        {
        }
    }
}
