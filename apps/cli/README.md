# pbi-ops

The command line for PBI-Ops, the open-source control plane for Power BI at scale. It asks a PBI-Ops server about its customers, reports and findings, starts an import, exports a report to a file, and publishes a new release of a report from a pipeline. It talks only to the PBI-Ops server you point it at, with an API key you create there under Integrations.

```bash
export PBIOPS_URL=https://fleet.example.com
export PBIOPS_API_KEY=pbiops_...
pbi-ops status
pbi-ops customers
pbi-ops findings --fail-if-any

release=$(pbi-ops release upload Statement.rdl --label 2.4)
pbi-ops rollout "$release" --pause-after-first-wave --apply --wait
```

Run `pbi-ops help` for every command.
