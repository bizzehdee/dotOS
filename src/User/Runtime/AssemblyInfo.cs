using System.Runtime.CompilerServices;

// The trusted test programs reach the runtime's raw calls and internals (#45); safe programs see only its public API.
[assembly: InternalsVisibleTo("kernel-tests")]
[assembly: InternalsVisibleTo("syscall-fuzzer")]
[assembly: InternalsVisibleTo("device-tests")]
[assembly: InternalsVisibleTo("subsystem-tests")]
