using System;
using System.Runtime.CompilerServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;

namespace DotKernel.Core.Boot
{
    // The runtime helpers' test scenarios (M3 #17). `runtime` uses each language feature the helpers make
    // possible and checks every result: classes holding references, virtual and interface calls (including
    // call sites that see several types, and default interface methods), casts, covariant array stores,
    // boxing, generics over structs, Span<T> and stackalloc, strings, delegates and a static constructor
    // run at run time. The others must each panic: a failed cast, a mismatched array store, a `throw`, and
    // a write past a stack buffer, which the stack cookie catches.
    internal static unsafe class RuntimeScenarios
    {
        private const int OverrunBuffer = 16;
        private const int OverrunBytes = 128;

        private static int s_checks;

        [KernelAllocates]
        public static void Run()
        {
            ReferenceFields();
            VirtualCalls();
            InterfaceCalls();
            DefaultInterfaceMethods();
            Casts();
            CovariantArrays();
            Boxing();
            GenericsOverStructs();
            Spans();
            Strings();
            Delegates();
            StaticConstructor();
            StructsWithReferences();

            KernelLog.Write("runtime: ");
            KernelLog.WriteDecimal((ulong)s_checks);
            KernelLog.WriteLine(" checks passed");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        public static void BadCast()
        {
            object shape = Factory.MakeShape(0);
            var rectangle = (Rectangle)shape;
            KernelLog.WriteDecimal((ulong)rectangle.Area());
        }

        [KernelAllocates]
        public static void ArrayStore()
        {
            Shape[] shapes = Factory.MakeSquares(1);
            shapes[0] = Factory.MakeShape(1);
        }

        [KernelAllocates]
        public static void Throw()
        {
            if (Factory.MakeShape(0).Area() >= 0)
                throw new ScenarioException();
        }

        // Writes past a stackalloc buffer whose length is only known at run time, the kind RyuJIT guards with
        // the stack cookie (it places the cookie above the frame's locals, and checks it before returning).
        // The overrun reaches the cookie, so the check fails fast before the smashed return address is used.
        public static void StackOverrun()
        {
            var length = Factory.Length(OverrunBuffer);
            var buffer = stackalloc byte[length];
            var count = length + Factory.Length(OverrunBytes);
            for (var i = 0; i < count; i++)
                buffer[i] = 0xA5;
            KernelLog.WriteHex(buffer[0], 2);
            KernelLog.WriteLine();
        }

        [KernelAllocates]
        private static void ReferenceFields()
        {
            Node head = null;
            for (var i = 1; i <= 100; i++)
                head = new Node(i, head);

            var sum = 0;
            for (var node = head; node != null; node = node.Next)
                sum += node.Value;
            Check(sum == 5050, "a linked list of 100 nodes sums to 5050");

            var holder = new Holder();
            holder.Node = head;
            holder.Node = holder.Node.Next;
            Check(holder.Node.Value == 99, "a reference field stores and reloads");
        }

        [KernelAllocates]
        private static void VirtualCalls()
        {
            Check(Factory.MakeShape(0).Area() == 9, "Square(3).Area() is 9");
            Check(Factory.MakeShape(1).Area() == 12, "Rectangle(3, 4).Area() is 12");
            Check(Factory.MakeShape(0).Describe() == 1, "a virtual method not overridden");
            Check(Factory.MakeShape(1).Describe() == 2, "an overridden virtual method");
        }

        // One call site sees all five implementers several times: the first fills its cell's cache and the
        // others are resolved through the dispatch map; a second site exercises a cache hit.
        [KernelAllocates]
        private static void InterfaceCalls()
        {
            var total = 0;
            for (var round = 0; round < 3; round++)
            {
                for (var kind = 0; kind < 5; kind++)
                    total += Factory.MakeMeasure(kind).Length();
            }

            Check(total == 3 * (10 + 20 + 30 + 40 + 50), "an interface call site sees five types");

            var same = 0;
            var tape = Factory.MakeMeasure(1);
            for (var i = 0; i < 10; i++)
                same += tape.Length();
            Check(same == 200, "an interface call site sees one type");

            IShape shape = Factory.MakeShape(1);
            Check(shape.Area() == 12, "an interface implemented by a base class");
        }

        [KernelAllocates]
        private static void DefaultInterfaceMethods()
        {
            Check(Factory.MakeMeasure(0).Twice() == 20, "a default interface method");
            Check(Factory.MakeMeasure(4).Twice() == 500, "a default interface method overridden");
        }

        [KernelAllocates]
        private static void Casts()
        {
            object square = Factory.MakeShape(0);
            object rectangle = Factory.MakeShape(1);
            Check(square is Square, "is the exact class");
            Check(square is Shape, "is a base class");
            Check(!(square is Rectangle), "is not a sibling class");
            Check(square is IShape, "is an interface the base class implements");
            Check(!(square is IMeasure), "is not an unrelated interface");
            Check((rectangle as Square) == null, "as gives null for a sibling class");
            Check(((Shape)rectangle).Area() == 12, "a cast to a base class");
            Check(((IShape)square).Area() == 9, "a cast to an interface");

            object squares = Factory.MakeSquares(2);
            Check(squares is Shape[], "an array of a class is an array of its base class");
            Check(squares is object[], "an array of a class is an array of object");
            Check(!(squares is Rectangle[]), "an array of a class is not an array of a sibling");
            Check(squares is Array, "an array is a System.Array");

            object integers = new int[1];
            Check(integers is uint[], "int[] is uint[], as in .NET");
            Check(!(integers is long[]), "int[] is not long[]");
        }

        [KernelAllocates]
        private static void CovariantArrays()
        {
            Shape[] shapes = Factory.MakeSquares(2);
            shapes[0] = new Square(5);
            shapes[1] = null;
            Check(shapes[0].Area() == 25 && shapes[1] == null, "storing the element type and null into a covariant array");

            var objects = new object[3];
            objects[0] = shapes[0];
            objects[1] = "text";
            objects[2] = Factory.Box(7);
            Check(objects[0] is Square && objects[1] is string && (int)objects[2] == 7, "an object[] holds anything");
        }

        [KernelAllocates]
        private static void Boxing()
        {
            var boxed = Factory.Box(42);
            Check((int)boxed == 42, "box and unbox an int");

            object colour = Colour.Blue;
            Check((Colour)colour == Colour.Blue, "box and unbox an enum");
            Check((int)colour == 2, "unbox an enum as its underlying type");
            Check(colour is Colour, "is an enum");

            int? present = Factory.Length(5);
            object presentBoxed = present;
            Check(presentBoxed is int && (int)presentBoxed == 5, "a Nullable with a value boxes as its value");
            int? back = (int?)presentBoxed;
            Check(back.HasValue && back.GetValueOrDefault() == 5, "unbox to a Nullable");

            int? absent = Factory.Length(-1) < 0 ? null : 1;
            object absentBoxed = absent;
            Check(absentBoxed == null, "an empty Nullable boxes to null");
            int? none = (int?)absentBoxed;
            Check(!none.HasValue, "null unboxes to an empty Nullable");

            object point = new Point { X = 3, Y = 4 };
            var copy = (Point)point;
            Check(copy.X == 3 && copy.Y == 4, "box and unbox a struct");
        }

        [KernelAllocates]
        private static void GenericsOverStructs()
        {
            var stack = new ValueStack<Point>(4);
            for (var i = 0; i < 4; i++)
                stack.Push(new Point { X = i, Y = i * 10 });
            var top = stack.Pop();
            Check(top.X == 3 && top.Y == 30 && stack.Count == 3, "a generic class over a struct");
            Check(Pick(1L, 2L, first: false) == 2, "a generic method over long");
            Check(Pick(new Point { X = 7 }, default, first: true).X == 7, "a generic method over a struct");
        }

        private static void Spans()
        {
            Span<int> numbers = stackalloc int[16];
            for (var i = 0; i < numbers.Length; i++)
                numbers[i] = i;
            var middle = numbers.Slice(4, 8);
            Check(middle.Length == 8 && middle[0] == 4 && middle[7] == 11, "stackalloc into a Span and slice it");

            numbers.Slice(0, 8).CopyTo(numbers.Slice(2));
            Check(numbers[2] == 0 && numbers[9] == 7, "an overlapping CopyTo moves forwards correctly");
            numbers.Slice(2, 8).CopyTo(numbers);
            Check(numbers[0] == 0 && numbers[7] == 7, "an overlapping CopyTo moves backwards correctly");

            Span<Point> points = stackalloc Point[4];
            points.Fill(new Point { X = 1, Y = 2 });
            points[3].Y = 9;
            Check(points[0].X == 1 && points[3].Y == 9, "Fill a Span of a struct");
            points.Clear();
            Check(points[3].Y == 0, "Clear a Span");

            ReadOnlySpan<int> view = numbers;
            Span<int> target = stackalloc int[16];
            Check(view.TryCopyTo(target) && target[15] == numbers[15], "a ReadOnlySpan copies into a Span");
            Check(!view.TryCopyTo(target.Slice(1)), "TryCopyTo refuses a short destination");
        }

        [KernelAllocates]
        private static void Strings()
        {
            var text = new string('k', 5);
            Check(text.Length == 5 && text[0] == 'k' && text[4] == 'k', "new string('k', 5)");
            Check(new string('k', 0).Length == 0, "new string of length 0");
        }

        [KernelAllocates]
        private static void Delegates()
        {
            Transform doubler = Double;
            Check(doubler(21) == 42, "a delegate to a static method");

            var scale = new Scale(3);
            Transform scaler = scale.Apply;
            Check(scaler(5) == 15, "a delegate to an instance method");

            var offset = Factory.Length(4);
            Transform adder = value => value + offset;
            Check(adder(6) == 10, "a lambda capturing a local");
        }

        private static void StaticConstructor()
        {
            Check(LazyStatics.Value == LazyStatics.Expected, "a static constructor run on first access");
        }

        [KernelAllocates]
        private static void StructsWithReferences()
        {
            var holder = new PairHolder();
            var pair = new ShapePair { First = Factory.MakeShape(0), Second = Factory.MakeShape(1), Tag = 5 };
            holder.Pair = pair;
            var copy = holder.Pair;
            Check(copy.First.Area() == 9 && copy.Second.Area() == 12 && copy.Tag == 5, "a struct holding references copies");
        }

        private static int Double(int value) => value * 2;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static T Pick<T>(T a, T b, bool first) where T : struct => first ? a : b;

        private static void Check(bool condition, string what)
        {
            if (!condition)
            {
                KernelLog.Write("runtime check failed: ");
                KernelLog.WriteLine(what);
                KernelStop.Fail("runtime check failed");
            }

            s_checks++;
        }
    }

    // Opaque sources, so ILC cannot see the concrete types and must call through the helpers.
    internal static class Factory
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        [KernelAllocates]
        public static Shape MakeShape(int kind) => kind == 0 ? new Square(3) : new Rectangle(3, 4);

        [MethodImpl(MethodImplOptions.NoInlining)]
        [KernelAllocates]
        public static Square[] MakeSquares(int length) => new Square[length];

        [MethodImpl(MethodImplOptions.NoInlining)]
        [KernelAllocates]
        public static IMeasure MakeMeasure(int kind) => kind switch
        {
            0 => new Ruler(),
            1 => new Tape(20),
            2 => new Chain(3),
            3 => new Laser(4),
            _ => new Pace(5),
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        [KernelAllocates]
        public static object Box(int value) => value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Length(int value) => value;
    }

    internal interface IShape
    {
        int Area();
    }

    internal abstract class Shape : IShape
    {
        public abstract int Area();

        public virtual int Describe() => 1;
    }

    internal sealed class Square : Shape
    {
        private readonly int _side;

        public Square(int side) => _side = side;

        public override int Area() => _side * _side;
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

        public override int Describe() => 2;
    }

    internal interface IMeasure
    {
        int Length();

        int Twice() => Length() * 2;
    }

    internal sealed class Ruler : IMeasure
    {
        public int Length() => 10;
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

        public int Length() => _links * 10;
    }

    internal sealed class Laser : IMeasure
    {
        private readonly int _tenths;

        public Laser(int tenths) => _tenths = tenths;

        public int Length() => _tenths * 10;
    }

    internal sealed class Pace : IMeasure
    {
        private readonly int _steps;

        public Pace(int steps) => _steps = steps;

        public int Length() => _steps * 10;

        public int Twice() => 500;
    }

    internal sealed class Node
    {
        public readonly int Value;
        public readonly Node Next;

        public Node(int value, Node next)
        {
            Value = value;
            Next = next;
        }
    }

    internal sealed class Holder
    {
        public Node Node;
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

    internal enum Colour
    {
        Red = 1,
        Blue = 2,
    }

    internal sealed class ValueStack<T> where T : struct
    {
        private readonly T[] _items;

        [KernelAllocates]
        public ValueStack(int capacity) => _items = new T[capacity];

        public int Count { get; private set; }

        public void Push(T item) => _items[Count++] = item;

        public T Pop() => _items[--Count];
    }

    internal delegate int Transform(int value);

    internal sealed class Scale
    {
        private readonly int _factor;

        public Scale(int factor) => _factor = factor;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public int Apply(int value) => value * _factor;
    }

    internal sealed class ScenarioException : Exception
    {
    }

    // Its initialiser reads the heap's state, which ILC cannot know at compile time, so the static
    // constructor runs at run time, on first access, through the class-constructor runner.
    internal static class LazyStatics
    {
        public const int Expected = 1234;

        public static readonly int Value = KernelHeap.Ready ? Expected : -1;
    }
}
