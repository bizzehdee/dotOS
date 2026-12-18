using System.Collections.Generic;
using DotKernel.User.Runtime;

namespace DotKernel.Samples.HelloApp
{
    /// <summary>A sample app: safe C#, a little of the BCL, and its arguments.</summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var words = new List<string>(args);
            words.Sort((a, b) => string.CompareOrdinal(a, b));
            Debug.Print($"hello-app: hello from an app, {args.Length} arguments, sorted: {string.Join(",", words.ToArray())}");
            return 0;
        }
    }
}
