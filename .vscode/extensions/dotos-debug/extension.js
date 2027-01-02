// Lets VS Code start GDB's own debug adapter for the kernel (#192) and for apps (#204). All the work is in build/debug.sh and dk debug, so that other editors can use
// it too.
'use strict';

const fs = require('fs');
const path = require('path');
const vscode = require('vscode');

const kernel = 'dotos-kernel';
const app = 'dotos-app';
const defaultPort = 1234;
const defaultAppPort = 4446;
const architectures = ['x64', 'arm64', 'riscv64'];

// Where MSYS2 is, whose tools the scripts use on Windows, and the name of its environment (#209). As in tools/Dk/ScriptHost.cs.
const msys = 'C:\\msys64';
const msysBash = '\\usr\\bin\\bash.exe';
const msysEnvironment = arch => (arch === 'arm64' ? 'CLANGARM64' : 'UCRT64');
const homebrew = ['/opt/homebrew/bin', '/usr/local/bin'];

// How a script of the repository is started: by itself on Linux, with Homebrew's bash on macOS, whose own is too old, and with that of MSYS2 on Windows.
function forScript(script, platform, arch, given, exists) {
    if (platform === 'win32') {
        const env = { MSYSTEM: msysEnvironment(arch), CHERE_INVOKING: '1', MSYS2_PATH_TYPE: 'inherit' };
        return { command: given || msys + msysBash, args: ['-l', ...script.map(each => each.replaceAll('\\', '/'))], env };
    }

    const bash = given || (platform === 'darwin' ? homebrew.map(each => each + '/bash').find(exists) : undefined);
    return bash ? { command: bash, args: script, env: {} } : { command: script[0], args: script.slice(1), env: {} };
}

function checked(port) {
    if (!Number.isInteger(port) || port < 1 || port > 65535) {
        throw new Error('"port" must be a port number.');
    }

    return port;
}

// What GDB is asked for: which program it is, and where to connect. Its adapter knows only `attach` for a machine that is there already.
function resolve(folder, configuration) {
    if (!folder) {
        throw new Error('Open the dotOS repository as a folder to debug its kernel.');
    }

    if (!architectures.includes(configuration.arch)) {
        throw new Error(`"arch" must be one of ${architectures.join(', ')}.`);
    }

    const port = checked(configuration.port ?? defaultPort);

    return {
        ...configuration,
        port,
        program: path.join(folder.uri.fsPath, 'out', configuration.arch, 'kernel.elf'),
        target: `127.0.0.1:${port}`,
    };
}

function adapter(session) {
    const root = session.workspaceFolder.uri.fsPath;
    const { arch, port, boot, programs } = session.configuration;
    const mode = [...(boot === false ? ['--attach'] : []), ...(programs ?? []).flatMap(name => ['--program', String(name)])];
    const script = [path.join(root, 'build', 'debug.sh'), '--arch', arch, '--gdb-port', String(port), ...mode, '--', '-i', 'dap'];
    const { command, args, env } = forScript(script, process.platform, process.arch, process.env.DOTOS_BASH, fs.existsSync);
    return new vscode.DebugAdapterExecutable(command, args, { cwd: root, env });
}

// By then `dk debug --hand-over` has prepared it all, in the configuration's preLaunchTask: an app is attached and stopped, and a machine waits for a debugger.
function resolveApp(folder, configuration) {
    if (!configuration.program) {
        throw new Error('"program" must be the file that `dk debug --hand-over` left.');
    }

    return { ...configuration, target: `127.0.0.1:${checked(configuration.port ?? defaultAppPort)}` };
}

// One that knows every architecture, before one that may know only this computer's. An editor that was not started from a terminal may not have the directory of Homebrew
// on its path, and that of MSYS2 never is.
function findGdb(platform, arch, environment, exists) {
    const isWindows = platform === 'win32';
    const own = isWindows ? path.win32 : path.posix;
    const more = isWindows ? [`${environment.DOTOS_BASH?.toLowerCase().endsWith(msysBash) ? environment.DOTOS_BASH.slice(0, -msysBash.length) : msys}\\${msysEnvironment(arch).toLowerCase()}\\bin`]
        : platform === 'darwin' ? homebrew : [];
    const directories = [...(environment.PATH ?? '').split(own.delimiter).filter(own.isAbsolute), ...more];
    return ['gdb-multiarch', 'gdb'].flatMap(name => directories.map(directory => own.join(directory, isWindows ? name + '.exe' : name))).find(exists);
}

function appAdapter(session) {
    const gdb = session.configuration.gdb ?? findGdb(process.platform, process.arch, process.env, fs.existsSync);
    if (!gdb) {
        throw new Error('There is no GDB: install gdb-multiarch, or name one with "gdb".');
    }

    const setup = path.join(path.dirname(session.configuration.program), 'setup.gdb');
    return new vscode.DebugAdapterExecutable(gdb, ['-q', '-nx', '-ix', setup, '-i', 'dap']);
}

// GDB's first stop is where QEMU waits for it, in the firmware, or at an app's first instruction. What was asked for is the first breakpoint.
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
        vscode.debug.registerDebugConfigurationProvider(kernel, { resolveDebugConfiguration: resolve }),
        vscode.debug.registerDebugAdapterDescriptorFactory(kernel, { createDebugAdapterDescriptor: adapter }),
        vscode.debug.registerDebugAdapterTrackerFactory(kernel, { createDebugAdapterTracker: goOn }),
        vscode.debug.registerDebugConfigurationProvider(app, { resolveDebugConfigurationWithSubstitutedVariables: resolveApp }),
        vscode.debug.registerDebugAdapterDescriptorFactory(app, { createDebugAdapterDescriptor: appAdapter }),
        vscode.debug.registerDebugAdapterTrackerFactory(app, { createDebugAdapterTracker: goOn }));
}

module.exports = { activate, findGdb, forScript };
