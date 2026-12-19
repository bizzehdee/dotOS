using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.TestDriver
{
    /// <summary>The device interface the test driver claims to serve, so the manifest has an <c>interfaces</c> line.</summary>
    [IpcInterface(Protocol = 0x7E59)]
    public interface ITestDevice
    {
        [IpcMethod(1)]
        Status Ping();
    }

    /// <summary>
    /// The test driver's package description (#50): every kind of attribute dk-manifest reads, matched against a device
    /// tree node and an ACPI id that no machine has. Nothing loads it yet (#51 brings the Device subsystem).
    /// </summary>
    [Driver("test-driver", Version = "0.1.0", Kind = DriverKind.Device)]
    [Provides(typeof(ITestDevice))]
    [MatchDeviceTree("dotkernel,test-device")]
    [MatchAcpi("DKTE0001")]
    [MatchPci(0x1AF4, 0x10FF)]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Irq)]
    internal static class TestDriver
    {
        private static int Main()
        {
            Debug.Print("test-driver: started, driving nothing");
            return 0;
        }
    }
}
