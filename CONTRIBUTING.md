# Contributing

Bug reports and ideas are welcome as issues. For a larger change, please open an issue first, so that nobody works in vain.

## Build and test

| What | Command | Needs |
|---|---|---|
| Engine and CLI | `./scripts/ci-cli.sh` (Windows: `scripts\ci-cli.ps1`) | .NET 10 SDK |
| Everything | `./scripts/ci.sh` | .NET 10 SDK, Node.js 22+, Docker, Chrome, Helm |

There is no hosted CI at the moment: please run the script that covers your change before you open a pull request.

## Ground rules

- Warnings are errors, and a change in behaviour comes with a test.
- Every text on the dashboard exists in English and in Turkish (`dashboard/src/messages.ts`).
- A new dependency has to pass the licence gate (`eng/license-policy.json`).
- No real names, hosts, tokens or customer data in code, tests or samples.
- Code that decides a verdict is described in [docs/TRUST-KERNEL.md](docs/TRUST-KERNEL.md). Read it before changing any of it.

## Security problems

Please do not open a public issue for a vulnerability. Report it privately with *Report a vulnerability* on the repository's
Security tab.

Contributions are accepted under the [Apache License 2.0](LICENSE).
