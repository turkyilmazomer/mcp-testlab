# MCP TestLab

**Does an AI assistant pick the right tool on your MCP server, with the right arguments? How do you know it still does after
you change a tool's description?**

MCP TestLab tests [Model Context Protocol](https://modelcontextprotocol.io) servers the way they are really used: a language
model reads your tools, gets a user's question, and has to choose, call and interpret them. Every step is recorded, and
rules you wrote decide the result. It runs on your own machines and works with local models.

[Türkçe belgeler](docs/tr/README.md)

## The bug nobody sees in a chat window

A support assistant is asked to refund **$25**. It calls the right tool, for the right payment, and reports: *"The refund of $25
has been successfully processed."* Everything looks fine.

It sent `amount: 25`. The payment system counts in cents. **The customer gets $0.25.**

![A failed test: the user asks for $25, the model sends 25, the test expected 2500](docs/images/caught.png)

The tool's description never said which unit it wants. With one more sentence, *"The amount is in the smallest currency unit:
1000 means $10.00"*, the same test passes. Finding such sentences, and proving that they help, is what MCP TestLab is for.

In the same run the model was told *"Emma Wilson wants her money back"*. There are two customers called Emma Wilson. It did not
ask which one; it refunded the first.

![A run of ten tests: six passed, four failed, each with its reason](docs/images/run.png)

*Real results of qwen3:8b running locally, without a system prompt. The customers and payments are made up, and no refund ever
reached the server: the test answers for tools that change something. Run it yourself:
[samples/scenarios-payments](samples/scenarios-payments/README.md).*

## What it tests

| Kind of test | Question it answers | Needs a model |
|---|---|---|
| **Protocol** | Does the server speak MCP correctly, over stdio or Streamable HTTP, with a well-formed tool list? | No |
| **Tool** | Does a tool return the right result, and a proper error for bad input? | No |
| **Assistant** | Does a model choose the right tool, send the right arguments and use the answer correctly? | Yes |

- **Regression:** compare two runs, models or tool descriptions, and let a quality gate stop a release.
- **Repeated trials:** models do not answer the same way twice, so a test can run several times and report a rate.
- **AI-written drafts:** a model drafts tests from your tools. None of them counts until a person approves it.
- **Safe by default:** local runs call only tools marked read-only. For the others you prepare the answer the model sees.
- **Models:** OpenAI, Anthropic, Gemini, Ollama and any OpenAI-compatible endpoint.

## Try it in five minutes

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download). No database, no model and no key: the payments server from
the story above is in this repository, and a script plays the assistant, with the two mistakes qwen3:8b made.

```bash
# in one window, from the repository root: the server
dotnet run --project samples/demo-mcp-server-payments -- --port 5210

# in another: the tests
dotnet build McpSentinel.Cli.slnf
cd samples/scenarios-payments
S=../../src/hosts/McpSentinel.Cli/bin/Debug/net10.0/sentinel

$S discover                              # the server's tools, and whether it speaks MCP correctly
$S run tests --report md:summary.md      # ten tests: eight pass, two fail
$S run tests/partial-refund-in-cents.yaml --catalog-override overrides/refund-in-cents.yaml   # the clearer description: passes
```

With [Ollama](https://ollama.com), `$S run tests --models qwen3` asks a real model instead.

For your own server, `sentinel init` writes the first project file, and `sentinel --help` lists the commands by purpose. Exit
codes for CI: `0` passed · `1` failed · `2` could not be evaluated · `3` invalid input · `130` cancelled.

A test is a YAML file ([format](docs/SCENARIO-FORMAT.md), [examples](samples/scenarios-payments/tests)).

## The dashboard

For people who do not want to write YAML: connect a server, write or generate tests, approve them, run them, read the results
and decide on a release. In English and Turkish.

| Installation | For | Guide |
|---|---|---|
| Docker Compose | a quick look, development | [deployment/compose](deployment/compose/README.md) |
| One machine, no containers | one person; needs SQL Server and RabbitMQ | [deployment/standalone](deployment/standalone/README.md) |
| Kubernetes (Helm) | a team | [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) |

## State of the project

Young software, first written in December 2026. It has a large automated test suite, but please know what has **not** been
proven yet:

- It has been exercised mostly against the sample servers in this repository, very little against real ones.
- Of the model providers, Ollama has been used the most. The OpenAI, Anthropic and Gemini adapters were written from the
  documentation and tested with recorded answers, not live.
- No independent security review or penetration test has been done. Do not expose the dashboard to the internet.
- Windows has been tried far less than macOS.

Reports from real use are the most helpful contribution: please [open an issue](../../issues).

The product was called *MCP Sentinel* at first. The command (`sentinel`), the settings (`SENTINEL_*`), the file format
(`sentinel/v1`) and the code's namespaces keep that name.

## How it is built

```mermaid
flowchart LR
    web[Dashboard<br/>React] --> api
    vsc[VS Code extension] --> cli
    cli[CLI] --> api
    cli -. local engine .-> mcp
    api[Api<br/>ASP.NET Core] --> sql[(SQL Server)]
    api --> mq[[RabbitMQ]]
    mq --> worker[Workers]
    worker --> mcp[MCP servers under test]
    worker --> llm[Models]
```

The CLI and the workers run the same engine. The Api never contacts a server under test; only workers and the CLI do.

| Document | About |
|---|---|
| [Architecture](docs/ARCHITECTURE.md) and [decisions](docs/ARCHITECTURE-DECISIONS.md) | components, execution, why it is built this way |
| [Evaluation](docs/EVALUATION-SPEC.md) and [trust kernel](docs/TRUST-KERNEL.md) | what is measured, and the code that decides a verdict |
| [Scenario format](docs/SCENARIO-FORMAT.md) | the YAML files |
| [Security](docs/SECURITY.md) | threat model, secrets, network rules, masking |
| [Domain](docs/DOMAIN-MODEL.md), [database](docs/DATABASE-DESIGN.md), [workflows](docs/USER-WORKFLOWS.md), [CLI server protocol](docs/SERVE-PROTOCOL.md) | reference |

The design documents were written before and during development and describe some things that are planned, not built.
Identifiers such as `OQ-03`, `NFR-06` or `M5.1` point to planning notes that are not part of this repository.

## Contributing and licence

See [CONTRIBUTING.md](CONTRIBUTING.md). Licensed under the [Apache License 2.0](LICENSE).
