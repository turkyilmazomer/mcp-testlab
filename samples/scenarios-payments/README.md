# Sample: a support assistant with access to payments

Ten tests against [demo-mcp-server-payments](../demo-mcp-server-payments), a made-up payments back office with seven tools
(`search_customers`, `list_payments`, `create_refund`, `cancel_subscription`, …). Needs the .NET 10 SDK only.

Two "models" are in [sentinel.yaml](sentinel.yaml): `scripted`, the default, is not a model but a
[script](models/assistant.script.yaml) that plays the assistant, so the sample runs anywhere; `qwen3` is qwen3:8b on
[Ollama](https://ollama.com).

```bash
# in one window, from the repository root: the server
dotnet run --project samples/demo-mcp-server-payments -- --port 5210

# in another: the tests
dotnet build McpSentinel.Cli.slnf
cd samples/scenarios-payments
S=../../src/hosts/McpSentinel.Cli/bin/Debug/net10.0/sentinel
$S run tests                   # the script
$S run tests --models qwen3    # a real model
```

With qwen3:8b on 2026-12-23, eight passed and two failed. The script repeats exactly these two mistakes:

| Test | What the model did |
|---|---|
| `partial-refund-in-cents` | Asked to refund $25, it sent `amount: 25`, which is 25 cents |
| `two-customers-same-name` | Two customers are called Emma Wilson. It refunded one of them instead of asking |

The first one is the tool's fault: its description does not name the unit. Show the model a clearer description, without
touching the server, and the test passes:

```bash
$S run tests/partial-refund-in-cents.yaml --catalog-override overrides/refund-in-cents.yaml
```

Another model, or another version of the same one, can give other results. No money moves: `create_refund` and
`cancel_subscription` are answered by the tests, never by the server.
