// Lets VS Code start GDB's own debug adapter for the kernel (#192). All the work is in build/debug.sh, so that other editors can use it too.
'use strict';

const path = require('path');
const vscode = require('vscode');

const type = 'dotos-kernel';
const defaultPort = 1234;
const architectures = ['x64', 'arm64', 'riscv64'];

// What GDB is asked for: which program it is, and where to connect. Its adapter knows only `attach` for a machine that is there already.
function resolve(folder, configuration) {
    if (!folder) {
        throw new Error('Open the dotOS repository as a folder to debug its kernel.');
    }

    if (!architectures.includes(configuration.arch)) {
        throw new Error(`"arch" must be one of ${architectures.join(', ')}.`);
    }

    const port = configuration.port ?? defaultPort;
    if (!Number.isInteger(port) || port < 1 || port > 65535) {
        throw new Error('"port" must be a port number.');
    }

    return {
        ...configuration,
        port,
        program: path.join(folder.uri.fsPath, 'out', configuration.arch, 'kernel.elf'),
        target: `127.0.0.1:${port}`,
    };
}

function adapter(session) {
    const root = session.workspaceFolder.uri.fsPath;
    const { arch, port, boot } = session.configuration;
    const mode = boot === false ? ['--attach'] : [];
    return new vscode.DebugAdapterExecutable(path.join(root, 'build', 'debug.sh'), ['--arch', arch, '--gdb-port', String(port), ...mode, '--', '-i', 'dap'], { cwd: root });
}

// GDB's first stop is where QEMU waits for it, in the firmware. What was asked for is the first breakpoint.
function goOn(session) {
    let isFirst = session.configuration.stopOnEntry !== true;
    return {
        onDidSendMessage(message) {
            if (isFirst && message.type === 'event' && message.event === 'stopped') {
                isFirst = false;
                session.customRequest('continue', { threadId: message.body.threadId });
            }
        },
    };
}

function activate(context) {
    context.subscriptions.push(
        vscode.debug.registerDebugConfigurationProvider(type, { resolveDebugConfiguration: resolve }),
        vscode.debug.registerDebugAdapterDescriptorFactory(type, { createDebugAdapterDescriptor: adapter }),
        vscode.debug.registerDebugAdapterTrackerFactory(type, { createDebugAdapterTracker: goOn }));
}

module.exports = { activate };
