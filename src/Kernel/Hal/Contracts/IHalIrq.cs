namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The interrupt controller (plan §3.1): finds it from the platform description, routes device
    /// interrupts to the boot CPU, and says which interrupt arrived, on every CPU.
    /// </summary>
    internal unsafe interface IHalIrq
    {
        /// <summary>
        /// Finds and sets up the controller with every device input masked. False when the platform
        /// describes none this HAL can drive; nothing else here may then be called.
        /// </summary>
        static abstract bool Initialise(PlatformAccess* platform);

        /// <summary>The controller, for the boot report (such as "x2APIC + IOAPIC" or "GICv3").</summary>
        static abstract string ControllerName { get; }

        /// <summary>How many device interrupt inputs the controller has.</summary>
        static abstract uint InputCount { get; }

        /// <summary>Anything else the boot report should say ("legacy PIC masked"), or "".</summary>
        static abstract string Notes { get; }

        /// <summary>
        /// Sets up another CPU's part of the controller as it starts (#24): what it needs to take its timer and
        /// IPIs. Device interrupts stay routed to the boot CPU.
        /// </summary>
        static abstract void InitialiseCpu();

        /// <summary>This CPU stops (#101), interrupts masked: it is to get no more.</summary>
        static abstract void LeaveCpu();

        /// <summary>Routes <paramref name="line"/> to this CPU and unmasks it. False if the number is out of range.</summary>
        static abstract bool TryEnable(IrqLine line);

        /// <summary>Masks device interrupt <paramref name="number"/>.</summary>
        static abstract void Disable(uint number);

        /// <summary>
        /// Called from the trap path for a <see cref="TrapKind.Interrupt"/> trap: claims the interrupt
        /// from the controller and says what it is.
        /// </summary>
        static abstract InterruptSource Acknowledge(TrapFrame* frame);

        /// <summary>Signals end of interrupt for a <see cref="InterruptKind.Timer"/> or <see cref="InterruptKind.Device"/> source.</summary>
        static abstract void Complete(InterruptSource source);

        /// <summary>
        /// Allocates one message-signalled interrupt (#54) for the device with requester id <paramref name="deviceId"/>:
        /// its <paramref name="number"/> in this controller's MSI range (<see cref="IsMsi"/>), and the address and data the
        /// device writes to raise it. False where the controller has no MSI support or no free vector. The core makes
        /// this and <see cref="FreeMsi"/> one at a time, so an implementation needs no lock of its own.
        /// </summary>
        static abstract bool TryAllocateMsi(uint deviceId, out uint number, out ulong address, out uint data);

        /// <summary>Whether this controller can deliver MSIs at all (#54): riscv64 needs the IMSIC, x64 has them always.</summary>
        static abstract bool HasMsi { get; }

        /// <summary>
        /// Where the FADT's SCI_INT <paramref name="interrupt"/> arrives, and how (#66); false where the platform has no such
        /// interrupt.
        /// </summary>
        static abstract bool TryGetEventLine(uint interrupt, out IrqLine line);

        /// <summary>Gives back an MSI <see cref="TryAllocateMsi"/> made.</summary>
        static abstract void FreeMsi(uint number);

        /// <summary>Whether <paramref name="number"/> is an MSI: edge-triggered, never masked at the controller.</summary>
        static abstract bool IsMsi(uint number);
    }
}
