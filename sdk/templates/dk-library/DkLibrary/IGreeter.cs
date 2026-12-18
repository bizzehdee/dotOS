using DotKernel.Abi;
using DotKernel.Ipc;

namespace DkLibrary
{
    /// <summary>
    /// A service other processes call over IPC. The generator writes GreeterProxy (the client side, built on an Endpoint)
    /// and GreeterDispatcher (the server side, for IpcServer.Serve). Change the protocol number to one of your own.
    /// </summary>
    [IpcInterface(Protocol = 0x0100)]
    public interface IGreeter
    {
        [IpcMethod(1)]
        Status Greet(string name, out string greeting);

        [IpcMethod(2)]
        Status Calls(out ulong count);
    }
}
