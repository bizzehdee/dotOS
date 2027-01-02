using DotOS.Abi;
using DotOS.Drivers;
using DotOS.User.Runtime;

namespace DkDriver.SystemTests
{
    /// <summary>It matches the same device as the driver, and runs the tests once it is given that.</summary>
    [Driver("DK_DRIVER_NAME-tests", Version = "0.1.0")]
    [MatchPci(0x1234, 0x11E8)]
    [Provides(typeof(IFactorial))]
    [Requires(DriverResources.Mmio)]
    internal sealed class Program : IDriver
    {
        private static int Main() => DriverHost.Run(new Program());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            config.Enable(PciCommand.MemorySpace);
            status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;

            var tests = new TestRun();
            FactorialDevice opened = null;
            tests.Run("the device is known", () => TestRun.Check(FactorialDevice.Open(registers, out opened) == Status.Ok, "it is another one"));
            tests.Run("the device computes", () =>
            {
                TestRun.Check(opened.Compute(12, out var result) == Status.Ok, "it gave no answer");
                TestRun.Check(result == 479001600, "12! is not " + result.ToString());
            });
            tests.Run("nothing is asked of a device that is going", () =>
            {
                opened.Retire();
                TestRun.Check(opened.Compute(3, out _) == Status.DeviceRemoved, "it answered");
            });
            tests.Finish();
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Suspend() => Status.Ok;

        public Status Stop() => Status.Ok;
    }
}
