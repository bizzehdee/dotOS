using DotKernel.User.Runtime;

namespace DkApp
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            Debug.Print(Greeting.For(args));
            return 0;
        }
    }
}
