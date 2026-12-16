namespace DotKernel.RuntimeHelperProbe
{
    internal interface IShape
    {
        int Area();
    }

    internal abstract class Shape : IShape
    {
        public abstract int Area();

        public virtual T Echo<T>(T value) => value;
    }

    internal sealed class Square : Shape
    {
        private readonly int _side;

        public Square(int side) => _side = side;

        public override int Area() => _side * _side;

        public override T Echo<T>(T value) => value;
    }

    internal sealed class Rectangle : Shape
    {
        private readonly int _width;
        private readonly int _height;

        public Rectangle(int width, int height)
        {
            _width = width;
            _height = height;
        }

        public override int Area() => _width * _height;
    }

    // Implemented by enough unrelated classes that ILC's whole-program view cannot replace a call through
    // it with type tests, so the call must go through an interface dispatch cell.
    internal interface IMeasure
    {
        int Length();
    }

    internal sealed class Ruler : IMeasure
    {
        public int Length() => 30;
    }

    internal sealed class Tape : IMeasure
    {
        private readonly int _length;

        public Tape(int length) => _length = length;

        public int Length() => _length;
    }

    internal sealed class Chain : IMeasure
    {
        private readonly int _links;

        public Chain(int links) => _links = links;

        public int Length() => _links * 20;
    }

    internal sealed class Laser : IMeasure
    {
        private readonly int _nanoseconds;

        public Laser(int nanoseconds) => _nanoseconds = nanoseconds;

        public int Length() => _nanoseconds * 30;
    }

    internal sealed class Pace : IMeasure
    {
        private readonly int _steps;

        public Pace(int steps) => _steps = steps;

        public int Length() => _steps * 75;
    }

    internal struct LargeStruct
    {
#pragma warning disable CS0649
        public long A0, A1, A2, A3, A4, A5, A6, A7, A8, A9, A10, A11, A12, A13, A14, A15;
#pragma warning restore CS0649
    }

    internal static class StaticWithConstructor
    {
        public static readonly int Value = Compute(Features.Seed);

        private static int Compute(int seed) => seed * 3 + 1;
    }

    internal static class GenericHolder<T>
    {
        public static T Value;
    }

    internal static class ThreadLocalHolder
    {
        [System.ThreadStatic]
        public static int Value;
    }

    internal delegate int Transform(int value);

    internal sealed class Scale
    {
        private readonly int _factor;

        public Scale(int factor) => _factor = factor;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public int Apply(int value) => value * _factor;
    }

    internal sealed class Holder
    {
        public Shape Shape;
    }

    internal struct ShapePair
    {
        public Shape First;
        public Shape Second;
        public int Tag;
    }

    internal sealed class PairHolder
    {
        public ShapePair Pair;
    }

    internal struct Point
    {
        public int X;
        public int Y;
    }

    internal sealed class ValueBox<T> where T : struct
    {
        private readonly T _value;

        public ValueBox(T value) => _value = value;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public T Get() => _value;
    }

    internal sealed class ProbeException : System.Exception
    {
    }
}
