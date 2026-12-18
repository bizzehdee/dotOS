# An option such as --app inside an MSBuild XML comment stops the project loading

Established: 2026-12-18

XML forbids `--` inside a comment, so a project, props or targets file whose comment mentions a command-line option
(`--version`, `--app`) fails to load with MSB4024/MSB4025 ("An XML comment cannot contain '--'"). Inside a package the
error names the extracted file in the NuGet cache, and an earlier symptom can be an unrelated-looking MSB4022 about
`$(MicrosoftNETBuildTasksAssembly)` (the SDK's targets were never imported).

**Evidence:** `sdk/Directory.Build.props` and the packed `Sdk/Sdk.targets` (#47) both failed this way.
`DkCommandLineTests.TheTemplatesPinTheTestsXunitThroughATokenAndEveryXmlFileParses` now parses every XML file under `sdk/`
and `samples/`.

**Apply:** describe options in XML comments in words ("its app option"), or keep them out of comments.
