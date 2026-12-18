using DotKernel.Abi;

namespace DkLibrary
{
    /// <summary>The service's implementation, which the generated dispatcher calls.</summary>
    public sealed class Greeter : IGreeter
    {
        private ulong _calls;

        public Status Greet(string name, out string greeting)
        {
            _calls++;
            if (name.Length == 0)
            {
                greeting = "";
                return Status.InvalidArgument;
            }

            greeting = "hello, " + name;
            return Status.Ok;
        }

        public Status Calls(out ulong count)
        {
            count = _calls;
            return Status.Ok;
        }
    }
}
