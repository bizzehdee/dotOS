# How VS Code's debug adapters drive GDB, and testing them without a screen

Established: 2027-01-01 (#192), 2027-01-02 (#204)

- **The C/C++ extension (`cppdbg`) puts `--interpreter=mi` before `miDebuggerArgs`.** A script given as `miDebuggerPath` gets it as its first argument, so its
  own options cannot end with `--`.
- **It pauses with SIGINT to the process that it started.** A script in between has to pass that on, and go on waiting: a trapped signal ends Bash's `wait`.
- **Both count anything on standard output as the protocol.** QEMU's serial console and the build scripts' messages have to go elsewhere.
- **GDB's DAP server loads the program only at `configurationDone`.** Breakpoints set before are answered as not verified, and the answer to `attach` comes last.
  Its first stop is where QEMU waits, so an editor would stand in the firmware at each start.
- GDB tries again while a TCP connection is refused (`set tcp connect-timeout`), so nothing has to find out whether QEMU listens yet. Looking by connecting would
  itself be a debugger that attaches.
- **VS Code runs without a screen:** `code --ozone-platform=headless` with a `--user-data-dir` and `--extensions-dir` of its own, `--extensionDevelopmentPath` and
  `--extensionTestsPath`. `onDidChangeActiveStackItem` says nothing about a frame without source: listen to the adapter's `stopped` instead.

- **A debug adapter has nowhere to ask or to say something before its session.** Tasks have a terminal. So what needs the owner's answer is in `preLaunchTask`, and the
  adapter starts a plain GDB on an app that is attached and stopped already.
- **A background task that runs already satisfies `dependsOn` at once**, and one that has just started does so at its `endsPattern`. An `${input:…}` in such a task asks again
  at every start all the same; a `${config:…}` does not.
- `miDebuggerPath` may be a bare name on the PATH.
- To answer a guest in such a trial, `sendText` to the task's terminal reaches QEMU's serial console.

**Evidence:** sessions of VS Code 1.151 with both adapters on x64, arm64 and riscv64; `KernelDebugAdapterTests`.

**Apply:** to any debugger start for an editor (#204, #205), and to check an extension before a person does.
