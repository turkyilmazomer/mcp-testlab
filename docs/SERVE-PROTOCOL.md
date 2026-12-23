# `sentinel serve --stdio` — local protocol, version 1

The VS Code extension (ARCHITECTURE §11, ADR-013) never evaluates anything itself. It starts the CLI with
`sentinel serve --stdio` and talks to it over this protocol, so the editor, CI and the platform's workers run one
engine.

## Transport

- JSON-RPC 2.0 over the child process's stdin and stdout.
- Every message is framed as in the Language Server Protocol: the header `Content-Length: <n>` (UTF-8 bytes of the
  body), an empty line (`\r\n\r\n`), then the JSON body.
- Stdout carries protocol messages only. Every command's own output is captured and returned in results; diagnostics
  of the engine itself go to stderr.
- Requests are served one at a time, in order.
- The process ends after `shutdown`, on an `exit` notification, or when stdin closes.

## Versioning

`initialize` returns `protocolVersion`. A client that does not support the version must stop: the extension refuses a
different version and asks the user to update one side. Methods may be added within a version; changing or removing
one is a new version.

## Methods

| Method | Params | Result |
|---|---|---|
| `initialize` | `{ clientName, protocolVersion }` | `{ protocolVersion: "1", engineVersion, methods[] }` |
| `shutdown` | — | `null`, then the process exits |
| `document/validate` | `{ text, path? }` | `{ kind, issues: [{ severity: error\|warning, code, message, path?, line?, column? }] }`. This is the engine's loader for the document's kind (Scenario, Project, QualityGatePolicy, JudgeRubric, DatasetManifest): schema, semantic rules and source positions (1-based), exactly as `sentinel validate`. |
| `project/describe` | `{ projectFile }` | `{ project, servers: [{ key, environments[] }] }` |
| `schemas/get` | `{ kind }` | The JSON Schema text of the kind (as published in `schemas/sentinel-v1/`) |
| `server/discover` | `{ projectFile, server, environment? }` | `{ server, environment, catalogHash, tools: [{ name, title?, description?, readOnly, destructive }], findings: [{ severity, code, message }], error }`. This is `sentinel discover` with its masked JSON output. A server that cannot be reached is a result with `error` set, not a protocol error. |
| `cli/execute` | `{ args[], env? }` | `{ exitCode, stdout, stderr }`. This runs any CLI command except `serve` exactly as the CLI does (exit codes as in ARCHITECTURE §12). `env` applies to this command only: the extension passes the platform token from the OS keychain as `SENTINEL_TOKEN`, and the engine's environment is not changed. |

## Errors

| Code | Meaning |
|---|---|
| `-32601` | The method is unknown. |
| `-32602` | A parameter is missing or invalid (the message names it). |
| `-32603` | The method failed (the message says why). |

The process keeps serving after an error.

## Evidence

`vscode-extension/test/engine.test.ts` drives the real `sentinel.dll serve --stdio` through the extension's own client.
It covers initialize, validation with positions, project description, schemas, captured CLI commands with a scoped
environment, a refused discovery, and unknown methods.
