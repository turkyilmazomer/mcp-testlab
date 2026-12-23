# CI templates

Central regression runs from CI (ARCHITECTURE §13). The pipeline deploys the MCP server, then asks the platform to run
a golden dataset against it; the platform's workers execute, its finalizer decides the run verdict and the quality
gate, and the gate decides the job's exit code. The run is release evidence on the platform (Release Readiness).

| File | CI system |
|---|---|
| `azure-devops/sentinel-central-run.yml` | Azure DevOps job template (parameters: platform URL, dataset, environment, server version, gate, baseline) |
| `gitlab/sentinel-central-run.gitlab-ci.yml` | GitLab hidden job `.sentinel-central-run` to `extends:` |
| `../docker/cli.Dockerfile` | The CLI image both templates run in |

Azure DevOps and GitLab are the OQ-11 default; Jenkins and GitHub Actions call the same command line.

## Setup

1. Build and push the CLI image: `docker build -f deployment/docker/cli.Dockerfile -t <registry>/mcp-sentinel/cli:<tag> .`
   Add the enterprise CA to it if the platform's certificate is issued by one.
2. On the platform, a project owner creates a **CI token** (project → CI tokens). Store it as a secret
   (`SENTINEL_TOKEN`): a secret pipeline variable in Azure DevOps, a masked and protected variable in GitLab.
3. The repository has a `sentinel.yaml` whose `metadata.project` is the platform project key.
4. Include the template and set the platform URL, dataset and environment (see each file's header).

## What the job does

- `--server-version` (default: the commit) labels the run; the platform links the label to the tool catalog the run
  observed (version tracking) and Release Readiness groups evidence by it.
- `--gate KEY` and `--baseline ID|TAG` are optional: by default the dataset's gate (or the project default policy) and
  the dataset's active `default` baseline apply.
- Reports: JUnit (scenarios and one `quality-gate` suite, published as test results), JSON (`schemas/reports/central-run-report.v1.schema.json`),
  Markdown (PR comments), HTML and SARIF (conformance and tool lint of the server's latest discovery).
- Exit codes: 0 passed, 1 gate failed, 2 inconclusive, 3 invalid input (also a mistyped option or command), 4 token
  or permission, 5 platform unreachable, 130 cancelled (a cancelled pipeline also cancels the central run).
- In a pipeline the CLI never asks a question and writes no color codes (output that is not a terminal, or a CI
  variable such as `CI`, `TF_BUILD`, `GITLAB_CI`, `GITHUB_ACTIONS`); `NO_COLOR=1` or `--no-color` force it anywhere.
  Add `--verbose` to see the technical details of an error; tokens are never printed.
- A pipeline uses `SENTINEL_TOKEN` (a CI token). `sentinel login` is for a person's own machine; when `SENTINEL_TOKEN`
  is set it is always used, whatever was stored on the agent.

`sentinel report export --execution <id> --report html:report.html …` writes the same reports later for any finished run.
