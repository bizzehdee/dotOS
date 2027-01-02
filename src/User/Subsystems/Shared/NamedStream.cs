using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS
{
    /// <summary>Finds a line to the outside by its name (#196), whatever others there are and in whatever order they came.</summary>
    internal static class NamedStream
    {
        private const string Driver = "virtio-console.";
        private const int MaxStreams = 8;

        /// <summary>False when it is not there, or not yet.</summary>
        public static bool TryOpen(DeviceManagerProxy device, string name, out Endpoint stream)
        {
            for (var i = 0; i < MaxStreams; i++)
            {
                if (device.OpenSession(Driver + i.ToString(), out stream) != Status.Ok)
                    continue;
                if (new ByteStreamProxy(stream).Name(out var found) == Status.Ok && found == name)
                    return true;
                stream.Close();
            }

            stream = default;
            return false;
        }
    }
}
