# Command line

`pbi-ops` asks a PBI-Ops server about its customers, reports and findings, starts an import, exports a report to a file, and publishes a new release of a report. It is for people at a terminal and for pipelines.

It talks only to the PBI-Ops server you point it at, through the [host API](host-api.md). It never talks to Power BI itself, so it can do nothing the server would not do for the key it is given.

## Install

It is a .NET tool and needs the .NET 10 runtime or later. Each release of PBI-Ops has the package attached; download `PbiOps.Cli.<version>.nupkg` into a folder and install from there:

```bash
dotnet tool install --global PbiOps.Cli --add-source ./folder-with-the-package
```

From a clone of the repository it runs without installing:

```bash
dotnet run --project apps/cli -- status
```

## Point it at a server

Create an API key in PBI-Ops under Integrations. Then:

```bash
export PBIOPS_URL=https://fleet.example.com
export PBIOPS_API_KEY=pbiops_...
```

`--url` and `--key` do the same for one command. Prefer the environment for the key: an option ends up in the shell's history and in the list of running processes.

An address starting with `http://` is refused unless it is this machine, because the key would travel unprotected. Where the network between the command and the server is private, for example between two containers, set `PBIOPS_ALLOW_HTTP=true`.

## Commands

| Command | What it does |
|---|---|
| `pbi-ops status` | Whether Power BI is connected and how fresh the picture is. |
| `pbi-ops customers` | Every customer with its health. |
| `pbi-ops customer <customer>` | One customer with its workspaces and reports. |
| `pbi-ops reports <customer> [--name <name>]` | A customer's reports with their IDs. |
| `pbi-ops parameters <customer> <report>` | The parameters of a paginated report. |
| `pbi-ops findings [--customer <customer>] [--fail-if-any]` | What needs attention. |
| `pbi-ops import [--wait] [--timeout <seconds>]` | Read the fleet again. Needs a key that may manage. |
| `pbi-ops export <customer> <report> [--format <format>] [--param <name>=<value>]... [--out <file>]` | Export a report to a file. |
| `pbi-ops embed-token <customer> <report> [--username <name>] [--role <role>]... [--lifetime <minutes>]` | A token to show a report in a browser. |
| `pbi-ops expected` | The customers that are expected to exist. |
| `pbi-ops expected set <file>` | Replace that list. Needs a key that may manage. |
| `pbi-ops releases [--item <name>]` | The uploaded releases, newest first. |
| `pbi-ops release upload <file> [--item <name>] [--label <version>]` | Upload a `.rdl` or `.pbix` as a new release. Prints its ID. Needs a key that may manage. |
| `pbi-ops release <release> [--environment <env>]` | What changed in a release, and what was checked before a rollout. |
| `pbi-ops rollout <release> [options]` | Write a rollout of a release, and with `--apply` start it. Prints the plan's ID. Needs a key that may manage. |
| `pbi-ops plan <plan> [--wait]` | How far a plan has got. |
| `pbi-ops apply <plan> [--confirm <text>] [--wait]` | Start a plan that has been written. Needs a key that may manage. |

A customer is named by its name in any spelling, or by its ID. A report is named by its ID, or by its name when the customer has only one report of that name.

Add `--json` to any command to get the server's answer as JSON instead of text.

## How a command ends

| Exit code | Meaning |
|---|---|
| 0 | It did what was asked. |
| 1 | The server refused, could not be reached, or what was asked for failed. Why is on standard error. |
| 2 | The command was not written correctly. |

## Publishing from a pipeline

A build that produces a report file can deliver it to your customers without anyone opening PBI-Ops. Each step is also a step a person could take on the Catalog and Changes screens, with the same checks; see [Changes](changes.md).

Upload the file as a release. The release's ID is the only thing written to standard output, so it can be passed on:

```bash
release=$(pbi-ops release upload build/Statement.rdl --label "$BUILD_NUMBER")
```

The catalog item is the file's name without its extension, unless `--item` names another. `--label` is what you call the version; without it, the next free whole number is taken. Uploading publishes nothing. `pbi-ops release "$release"` shows what changed since the release before and what was checked.

Then write the rollout, start it and wait for it:

```bash
pbi-ops rollout "$release" --environment UAT --pause-after-first-wave --apply --wait
```

| Option | Meaning |
|---|---|
| `--environment <env>` | Where it goes. Needed when customers live in more than one environment. |
| `--target have\|everyone\|expected` | Who gets it: the customers that have the report (the default), every customer, or those that should have it. |
| `--customer <customer>` | Only this customer. |
| `--first-wave <n>`, `--wave-size <n>` | How many customers get it first, and in each wave after. |
| `--pause-after-first-wave` | Stop after the first wave until a person continues it in PBI-Ops. |
| `--apply` | Start it. Without it, the plan is written, its ID printed, and it waits for someone to apply it. |
| `--confirm <text>` | On a real Power BI estate, what the plan changes, as a person would type it: the workspace's name, or `N workspaces`. |
| `--wait`, `--timeout <seconds>` | Wait until it stops, for at most an hour unless given. |

Waiting ends with 0 when the rollout is done, and also when it paused after its first wave: that is where a pipeline hands over to a person. It ends with 1 when the rollout failed or a person stopped it, or when `--apply` was given and the plan could not be started; the plan is then written and the reason is on standard error. On a connection set to read-only, nothing is started.

The plan is recorded as written by `key: <the key's name>`, so name the key after the pipeline.

Where an owner requires [a second person](signing-in.md#a-second-person) for this kind of plan, `--apply` cannot start it: the command writes the plan, ends with 1 and says so. Once a person has approved it on its page, `pbi-ops apply <plan>` starts it. A key cannot approve a plan.

### With GitHub Actions

This repository has an action that does the steps above. It builds the command line from its own source, so the command line always matches the version of the action you use.

```yaml
- uses: alex-janjic/pbi-ops/.github/actions/publish@<version>
  with:
    url: https://fleet.example.com
    api-key: ${{ secrets.PBIOPS_API_KEY }}
    file: build/Statement.rdl
    version: ${{ github.run_number }}
    environment: UAT
    apply: true
```

| Input | Default | Meaning |
|---|---|---|
| `url` | | The PBI-Ops server. Required. |
| `api-key` | | A key that may manage. Required; pass it from a secret. |
| `file` | | The `.rdl` or `.pbix` to upload. Required. |
| `item` | the file's name | The catalog item. |
| `version` | the next whole number | What to call this version. |
| `environment` | | Where the rollout goes. |
| `target` | `have` | `have`, `everyone` or `expected`. |
| `pause-after-first-wave` | `true` | Stop after the first wave for a person to look. |
| `apply` | `false` | Start the rollout. Otherwise it is written and waits in PBI-Ops. |
| `confirm` | | On a real Power BI estate, what the plan changes. |
| `wait` | `true` | With `apply`, wait for the rollout to stop, and fail the step when it failed. |
| `timeout` | `3600` | How many seconds to wait. |

The action's outputs are `release-id` and `plan-id`.

## In a pipeline

Fail a nightly job when anything needs attention:

```bash
pbi-ops import --wait
pbi-ops findings --fail-if-any
```

Keep PBI-Ops's list of expected customers in step with your own system. The file holds one customer a line, optionally followed by a comma and your own ID for it; lines starting with `#` are skipped. `-` reads standard input:

```bash
your-crm export-customers | pbi-ops expected set -
```

Export last month's statement:

```bash
pbi-ops export contoso "Monthly statement" --format PDF \
  --param From=2026-02-01 --param To=2026-02-28 --out statement.pdf
```

On a connection set to read-only, `export` and `embed-token` end with 1 and the reason. See [What PBI-Ops may do](connecting.md#what-pbi-ops-may-do).
