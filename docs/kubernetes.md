# Kubernetes

The Helm chart in `deploy/helm/pbi-ops` runs PBI-Ops as one server. PostgreSQL is not part of it: use a managed database, or one your cluster already runs.

```bash
helm install fleet ./deploy/helm/pbi-ops -f my-values.yaml
```

Every setting is in `values.yaml`, each with what it is for. The ones most installations set:

```yaml
image:
  repository: ghcr.io/alex-janjic/pbi-ops
  tag: "1.0.0"

database:
  existingSecret: fleet-db          # a Secret with the key connection-string

publicUrl: https://fleet.example.com

ingress:
  enabled: true
  className: nginx
  host: fleet.example.com
  tlsSecretName: fleet-tls
```

## What the chart does

- **One server.** The deployment has one replica and replaces it by stopping the old server first, so two servers never work on the same database. See [More than one server](operations.md#more-than-one-server).
- **Health.** The pod is started once `/health/live` answers, which is after the database was upgraded. It takes traffic while `/health/ready` says the database answers and is up to date. See [Health](operations.md#health).
- **Locked down.** The server runs as a user that is not root, with a read-only file system, no added capabilities and no service account token unless a workload identity needs one.
- **Secrets stay in Secrets.** The connection string, the setup code, a service principal's secret, the mail server's password, the single sign-on client secret and the metrics token are read from Secrets. Pass your own, or give the connection string and setup code as values and the chart keeps them in one.
- **No Azure CLI.** There is none in the container, so that way of connecting is switched off. Connect with a workload identity or a service principal.

## Signing in to Power BI with a workload identity

On AKS with [Azure Workload Identity](https://learn.microsoft.com/azure/aks/workload-identity-overview), the server signs in as an identity no secret exists for:

1. Create a user-assigned managed identity, and a federated credential on it for the service account `system:serviceaccount:<namespace>:<release>-pbi-ops`.
2. Give that identity what [Connecting Power BI](connecting.md) asks of a service principal: membership of the security group allowed to use the read-only admin APIs.
3. Set:

```yaml
powerBi:
  managedIdentity:
    enabled: true
    clientId: <the identity's client ID>
serviceAccount:
  annotations:
    azure.workload.identity/client-id: <the identity's client ID>
```

Then choose **Managed identity** in the Connect step.

## Metrics

Metrics are on in the chart. With the Prometheus Operator in the cluster, `metrics.serviceMonitor.enabled: true` creates a ServiceMonitor. To ask scrapes for a token, put it in a Secret and name it in `metrics.token.existingSecret`; the ServiceMonitor sends it. What is measured is in [Operations](operations.md#metrics).

## Upgrading

Change `image.tag` and run `helm upgrade`. Back up the database first: the new server upgrades its tables when it starts, before it takes traffic.
