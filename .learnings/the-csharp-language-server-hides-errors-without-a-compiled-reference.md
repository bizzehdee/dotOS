# C#'s language server hides a project's errors until the project refers to a compiled assembly

Established: 2027-01-01 (#190)

The server that the C# extension of VS Code runs shows a project's semantic errors only when it takes the project for loaded. For that the project
has to have a reference to a compiled assembly (a reference to a project does not count), or define `System.Object` itself. Otherwise completion,
syntax errors and the IDE's hints work, and a wrong program looks right. Nothing in its log says so.

Our projects refer to projects alone. `AddEditorReference` in `src/Directory.Build.targets` adds one assembly in a design-time build, under an alias.
The corlib must not get it: the compiler takes an assembly for the core library only if it has no references, and everything then lacks `System.Object`.

- Analyzers and generators come from where their project would put them in the configuration at hand, which in an editor is Debug. Missing ones are
  passed over in silence.
- To ask the server without an editor: start `.roslyn/Microsoft.CodeAnalysis.LanguageServer --stdio` of the extension, send `solution/open`, wait for
  `workspace/projectInitializationComplete`. The client has to offer `didChangeWatchedFiles`, or the server uses up the inotify watches. Answer
  `null` to its configuration questions. Completion in the first file opened gave nothing in that set-up.

**Evidence:** the same wrong line in `tools/Dk` and in an app, before and after; `RegularCompilationTracker` in dotnet/roslyn (`hasSuccessfullyLoaded`);
extension 11.10.7.

**Apply:** when errors are missing in the editor but a build has them, and before changing what the projects under `src` refer to.
