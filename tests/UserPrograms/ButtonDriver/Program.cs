using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.ButtonDriver
{
    /// <summary>Prints what the firmware notifies on the fixed power button (#66), which has no hardware of its own.</summary>
    [Driver("button-driver", Version = "0.1.0")]
    [MatchBus("fixed-power-button")]
    [BootStart]
    internal sealed class ButtonDriver : IDriver, INotifiedDriver
    {
        private static int Main() => DriverHost.Run(new ButtonDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device) => Status.Ok;

        public Status Notify(DeviceContext device, uint value)
        {
            Debug.Print("the power button notified " + value);
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
