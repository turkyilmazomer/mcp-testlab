# One machine, no containers

The Api with the dashboard and one worker as plain .NET programs, against a SQL Server and a RabbitMQ that already
exist. For a trial or one person's use on a machine where containers are not an option. The guide for people is
[docs/tr/KURULUM.md §2b](../../docs/tr/KURULUM.md); production installations are DEPLOYMENT.md.

```
dotnet run deployment/standalone/setup.cs -- --sql "Server=localhost;Integrated Security=True;TrustServerCertificate=True"
dotnet run deployment/standalone/start.cs
```

| Program | What it does |
|---|---|
| `setup.cs` | Checks Node.js, SQL Server (2022 or newer) and RabbitMQ; creates passwords, the key ring certificate and exports the .NET development certificate into `.local/`; creates or upgrades the database (`deployment/sql/00-database.sql`, the EF migrations, `10-roles.sql`); builds the dashboard and publishes the Api and the worker into `.local/app/`. Safe to run again: that is also the upgrade. |
| `start.cs` | Starts the Api (local accounts, no identity provider) and the worker (pool `local`, a worker key). On the first start it signs in as the bootstrap administrator with a new password, creates the pool and the worker key through the Api, and prints the password once. Also starts the example MCP server (the fixture of `samples/`, on `127.0.0.1` at the port after the dashboard's) and tells the Api its address (`Sentinel:Example:ServerUrl`), so that the Getting-started page's example works here as on the development stack; `--no-example` leaves it out. Ends all of them on Ctrl+C, a closed window or a shutdown; `-- --stop` ends what an earlier start left running. |

Needs: .NET 10 SDK, Node.js 22+, SQL Server 2022+, RabbitMQ, and nuget.org and the npm registry while setting up.

## A machine that cannot build

Where packages cannot be downloaded (a company package mirror that lags, no route to nuget.org or npm), build a package
elsewhere and carry it over: `deployment/standalone/package.sh` writes `artifacts/mcp-sentinel-standalone.zip` with the
Api and dashboard, the worker, the command line tool and both programs already built, portable and framework-dependent
(started with `dotnet <program>.dll`). That machine then needs only the .NET 10 runtime, SQL Server and RabbitMQ:

```
setup.cmd --sql "Server=localhost;Integrated Security=True;TrustServerCertificate=True" --rabbitmq amqp://user@host:5672/vhost
start.cmd
```

A RabbitMQ user given without a password is asked for it, unseen; it is never needed on the command line.

What differs from a production installation, on purpose:

- The Api uses the login given with `--sql` (in production: the `sentinel_app` role only, and another login migrates).
- TLS is the .NET development certificate, valid on this machine only (`dotnet dev-certs https --trust`).
- Everything secret is in `.local/settings.local.json`, readable by its owner (git-ignored). `.local/keyring.pfx`
  protects stored secrets: without it they cannot be read.
  From a package these are kept outside the package's folder, in the person's profile
  (`%LOCALAPPDATA%\mcp-sentinel\standalone`, `~/Library/Application Support/…`, `~/.local/share/…`, or
  `SENTINEL_STANDALONE_HOME`), so that unpacking a newer package cannot remove them; an installation that still has
  them in the package's `.local` is moved once by setup. Step by step, for the person installing it:
  [docs/tr/TEK-BILGISAYAR.md](../../docs/tr/TEK-BILGISAYAR.md).
- The worker treats loopback as the platform's own network: an MCP server or model on the same machine needs a network
  rule that names it as a range (`127.0.0.1/32` and the port), as everywhere (SECURITY §8.2).

State on 2026-12-20: run end to end on macOS from the repository (setup, start, the built-in example, a model through
an OpenAI-compatible provider with a key) and from an unpacked package (setup against a broker with its own virtual
host and a password asked unseen, start, the built-in example). Not run on Windows yet.
