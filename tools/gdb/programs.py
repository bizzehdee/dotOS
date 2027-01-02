"""Finds drivers, services and apps in a dotOS machine for a GDB that is connected to QEMU, outside the machine.

    (gdb) source tools/gdb/programs.py
    (gdb) dotos-program virtio-blk out/x64/symbols/virtio-blk
    (gdb) break VirtioBlkDriver.cs:40

Each start of a program has a random address of its own. The kernel's is fixed when a debugger boots it, so this watches the kernel make a program's
first thread, from which the address follows, and the program's address space end. In between GDB has the program's symbols; before, a breakpoint in
its source waits. Nothing in the machine knows of it.
"""

import contextlib
import socket
import struct
import sys

import gdb

STARTED = "DotKernel_Kernel_DotKernel_Core_Threading_Scheduler__CreateUser"       # (name, space, entry, …)
ENDED = "DotKernel_Kernel_DotKernel_Core_Mm_AddressSpace__Destroy"                # (this)
ARGUMENTS = {"i386:x86-64": ("rdi", "rsi", "rdx"), "aarch64": ("x0", "x1", "x2"), "riscv:rv64": ("a0", "a1", "a2")}
LENGTH_OFFSET = 8           # in a string, after the method table; then its characters
MOST_NAME = 31              # characters of a program's name in the kernel
PAGE = 4096

_wanted = {}                # name: (file, entry in it)
_running = {}               # address space: (name, an address in its code)
_watches = []
_next = []                                                  # the connection that waits for its turn


def _argument(number):
    frame = gdb.selected_frame()
    names = ARGUMENTS.get(frame.architecture().name())
    if names is None:
        raise gdb.GdbError(f"{frame.architecture().name()} is no architecture of dotOS")
    return int(frame.read_register(names[number])) & 0xFFFF_FFFF_FFFF_FFFF


def _name(address):
    memory = gdb.selected_inferior()
    length, = struct.unpack("<i", memory.read_memory(address + LENGTH_OFFSET, 4))
    return bytes(memory.read_memory(address + LENGTH_OFFSET + 4, 2 * length)).decode("utf-16-le", "replace") if 0 < length <= MOST_NAME else ""


def _entry(file):
    try:
        with open(file, "rb") as program:
            header = program.read(32)
    except OSError as problem:
        raise gdb.GdbError(f"{file}: {problem.strerror}") from problem
    if len(header) < 32 or header[:5] != b"\x7fELF\x02":
        raise gdb.GdbError(f"{file} is no program of dotOS")
    return struct.unpack_from("<Q", header, 24)[0]


class _Watch(gdb.Breakpoint):
    """At a function's first instruction, where its arguments are still in their registers. It never stops the machine for the person."""

    def __init__(self, function, seen):
        # GDB's debug adapter tells the editor of internal ones too, which would list them as the person's.
        adapter = sys.modules.get("gdb.dap.breakpoint")
        with getattr(adapter, "suppress_new_breakpoint_event", contextlib.nullcontext)():
            super().__init__("*" + function, internal=True)
        self.silent = True
        self._seen = seen

    def stop(self):
        try:
            self._seen()
        except gdb.error as problem:
            gdb.write(f"dotos-program: {problem}\n", gdb.STDERR)
        return False


def _started():
    name, space = _name(_argument(0)), _argument(1)
    if name not in _wanted or space in _running:
        return                                              # a later thread of it
    file, entry = _wanted[name]
    load = _argument(2) - entry
    if load < 0 or load % PAGE != 0:
        return                                              # another program of that name
    gdb.execute(f'add-symbol-file "{file}" -o {load:#x}', to_string=True)
    _running[space] = (name, load + entry)


def _ended():
    gone = _running.pop(_argument(0), None)
    if gone is not None:
        gdb.execute(f"remove-symbol-file -a {gone[1]:#x}", to_string=True)


def _watch():
    try:
        gdb.parse_and_eval(f"(unsigned long)&{STARTED}")
    except gdb.error:
        return False
    _watches.extend((_Watch(STARTED, _started), _Watch(ENDED, _ended)))
    return True


def _watch_later(_):
    if _watches or _watch():
        gdb.events.new_objfile.disconnect(_watch_later)


class _Program(gdb.Command):
    """dotos-program NAME FILE: debug each start of the program NAME from now on. FILE is the program with its debug information."""

    def __init__(self):
        super().__init__("dotos-program", gdb.COMMAND_FILES)

    def invoke(self, argument, from_tty):
        given = gdb.string_to_argv(argument)
        if len(given) != 2:
            raise gdb.GdbError("usage: dotos-program NAME FILE")
        entry = _entry(given[1])
        # An editor gives GDB the kernel only later.
        if not _watches and not _watch():
            gdb.events.new_objfile.connect(_watch_later)
        # Breakpoints in its source wait for its start.
        gdb.execute("set breakpoint pending on")
        _wanted[given[0]] = (given[1], entry)



def _end_machine(_):
    connection = gdb.selected_inferior().connection
    if connection is None or connection.type != "remote":
        return
    gdb.events.stop.disconnect(_end_machine)
    # QEMU talks to one debugger at a time, and the next waits with what it has sent. This one gets its turn when GDB is gone, in whatever way, and
    # "k" ends the machine. At its own end GDB could not do it: it refuses "kill" while the machine runs, and an editor may not give it the time.
    host, _, port = connection.details.rpartition(":")
    try:
        _next.append(socket.create_connection((host, int(port)), timeout=5))
        _next[0].sendall(b"$k#6b")
    except (OSError, ValueError) as problem:
        gdb.write(f"dotos-end-machine: the machine will not end by itself: {problem}\n", gdb.STDERR)


class _EndMachine(gdb.Command):
    """dotos-end-machine: QEMU, to which GDB connects after this, ends when GDB does."""

    def __init__(self):
        super().__init__("dotos-end-machine", gdb.COMMAND_RUNNING)

    def invoke(self, argument, from_tty):
        gdb.events.stop.connect(_end_machine)


_Program()
_EndMachine()
# As build/debug.sh says: else GDB steps a riscv64 CPU while all breakpoints are out, and misses programs that start.
gdb.execute("set osabi none")
