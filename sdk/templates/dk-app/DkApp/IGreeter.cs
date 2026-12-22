using DotKernel.Abi;
using DotKernel.Ipc;

namespace DkApp
{
    /// <summary>
    /// The service this app offers. The generator makes GreeterProxy, which callers use, and GreeterDispatcher, which
    /// serves it. Pick a protocol number of your own; method numbers never change once released.
    /// </summary>
    [IpcInterface(Protocol = 0x0101)]
    public interface IGreeter
    {
        [IpcMethod(1)]
        Status Greet(string name, out string greeting);
    }
}
