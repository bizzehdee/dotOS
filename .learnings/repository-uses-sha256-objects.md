# The dotOS repository uses SHA-256 object IDs

Established: 2026-12-15

`bizzehdee/dotOS` on GitHub was created with SHA-256 object format. A clone or
`git init` with git's default (SHA-1) cannot fetch from it.

**Evidence:** `git fetch origin` from a default `git init` failed with
`fatal: mismatched algorithms: client sha1; server sha256`. Re-initialising with
`git init --object-format=sha256` fetched `origin/main` normally.

**Apply:** when re-creating a local repository, use `git init -b main
--object-format=sha256` before adding the remote, or `git clone` (which picks up
the format from the server). Tools and git versions without SHA-256 support
cannot work with this repository.
