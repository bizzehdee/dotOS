using System;

namespace DotKernel.Ipc
{
    /// <summary>
    /// Marks an interface whose calls cross processes (#46, plan §8): the IPC generator writes a proxy and a dispatcher for
    /// it. <see cref="Protocol"/> names the interface on the wire.
    /// </summary>
    [AttributeUsage(AttributeTargets.Interface, Inherited = false)]
    public sealed class IpcInterfaceAttribute : Attribute
    {
        public ushort Protocol { get; set; }
    }

    /// <summary>Gives a method of an <see cref="IpcInterfaceAttribute"/> interface its id on the wire (#46).</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class IpcMethodAttribute : Attribute
    {
        public IpcMethodAttribute(ushort id) => Id = id;

        public ushort Id { get; }
    }
}
