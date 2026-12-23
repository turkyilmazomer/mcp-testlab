# MCP TestLab for VS Code

The same engine as the CLI and the platform (ADR-013): the extension starts `sentinel serve --stdio` and only shows what
it says.

- **Authoring:** JSON-Schema validation and completion for `sentinel.yaml`, scenarios, gate policies and judge rubrics
  (through the Red Hat YAML extension when installed), and the engine's own validation as problems on save.
- **Scenario files:** CodeLens *Run* (local engine), *Run on the platform* (central workers, release evidence) and
  *Validate*. The CLI's report opens beside the file.
- **Discover Server Tools:** connect to a server environment of `sentinel.yaml`, list its tools in the explorer, and show
  conformance and tool-lint findings.
- **Platform:** *Sync Status / Pull / Push*, *Pull Golden Dataset*. The platform token is kept in the OS keychain
  (*Set Platform Token*); without one, the sign-in of `sentinel login` on this machine is used, so one sign-in serves
  the terminal and the editor. The URL comes from `mcpSentinel.platformUrl`, `SENTINEL_URL` or `platform.url`.

- **Terminal:** the bundled `sentinel` is on PATH in VS Code's integrated terminal, so CLI commands work there without
  installing anything else. *Sign In to an MCP Server (OAuth)* asks for a server's address and scopes and runs
  `sentinel auth login --url …` and `auth export` in a terminal.

Settings: `mcpSentinel.cliPath` (empty: the CLI bundled in this platform package), `mcpSentinel.platformUrl`.
