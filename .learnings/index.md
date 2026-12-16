# Learnings

- [repository-uses-sha256-objects.md](repository-uses-sha256-objects.md): the GitHub repository uses SHA-256 object IDs; read before initialising, cloning, or fixing a failed fetch.
- [agent-framework-local-modifications.md](agent-framework-local-modifications.md): which generated agent-framework files were changed for GitHub-issue task tracking; read before regenerating or updating the framework.
- [ilc-scanner-roots-managed-helpers.md](ilc-scanner-roots-managed-helpers.md): the twelve managed helpers every DotKernel system module must define for ILC; read before changing `DotKernel.Corlib` or upgrading ILCompiler.
- [updated-memory-safety-rules-not-enforced.md](updated-memory-safety-rules-not-enforced.md): the C# 15 `updated-memory-safety-rules` flag is silently ignored by SDK 11.0.100; read before relying on it or upgrading the SDK.
- [publishaot-cannot-use-custom-corlib.md](publishaot-cannot-use-custom-corlib.md): why the build calls ilc directly instead of using PublishAot; read before changing how ILC is invoked.
