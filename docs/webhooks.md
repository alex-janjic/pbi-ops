# Webhooks

A webhook is an address PBI-Ops sends a message to when something happens. An owner adds webhooks on the Integrations screen and chooses the events each one gets.

## Events

| Event | When |
|---|---|
| `import.finished` | An import ended. Carries its status and counts. |
| `customer.added`, `customer.removed` | An import found a customer that was not there before, or no longer found one. |
| `finding.opened`, `finding.resolved` | Something started or stopped needing attention between two imports. |
| `plan.finished` | A plan stopped: done, failed or stopped by a person. |
| `ping` | Someone pressed "Send a test". |

The very first import finds everything at once. If it opens more than 50 findings, they are not sent one by one; the import's own event carries the count.

## What is sent

A `POST` with a JSON body:

```json
{
  "id": "0193a4c2-8e5f-7c3a-9b1d-2f6e4a7c9d10",
  "event": "finding.opened",
  "at": "2026-03-02T06:14:09.412Z",
  "data": { "rule": "refresh-failed", "customer": "contoso", "subject": "Sales", "text": "..." }
}
```

and these headers:

| Header | Holds |
|---|---|
| `X-PbiOps-Event` | The event's name. |
| `X-PbiOps-Delivery` | The delivery's ID, the same as `id` in the body. The same on every attempt. |
| `X-PbiOps-Timestamp` | When this attempt was sent, in seconds since 1970. |
| `X-PbiOps-Signature` | `sha256=` followed by the signature, in lower-case hex. |

Answer with any `2xx` status within 10 seconds. Do the real work after answering.

## Checking a delivery is genuine

Each webhook has a signing secret, shown once when the webhook is added. The signature is an HMAC-SHA256, keyed with that secret, over the timestamp, a full stop and the body exactly as received:

```
HMAC-SHA256(secret, "<X-PbiOps-Timestamp>.<raw body>")
```

To check a delivery:

1. Compute that value from the raw body, before parsing it.
2. Compare it with the header in constant time.
3. Refuse a timestamp more than a few minutes old, so a recorded delivery cannot be sent again later.

```python
import hashlib, hmac, time

def genuine(secret: str, timestamp: str, body: bytes, signature: str) -> bool:
    if abs(time.time() - int(timestamp)) > 300:
        return False
    expected = "sha256=" + hmac.new(secret.encode(), timestamp.encode() + b"." + body, hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, signature)
```

```csharp
static bool Genuine(string secret, string timestamp, byte[] body, string signature)
{
    if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(timestamp)) > 300) return false;
    byte[] signed = [.. Encoding.UTF8.GetBytes(timestamp + "."), .. body];
    var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
    return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
}
```

## Retries

A delivery that is not answered with `2xx` is tried again after 1 minute, 5 minutes, 30 minutes, 2 hours and 12 hours, and then given up. Every attempt carries the same body and the same delivery ID, so a receiver can ignore one it has already handled. The Integrations screen shows how the latest deliveries of each webhook went.

An event is written to the database before it is sent, so it is not lost if the server restarts in between.

## Which addresses are allowed

- The address must start with `https://`.
- No user name or password in the address. Deliveries are signed instead.
- Not Microsoft's own services. The only way PBI-Ops talks to Power BI is its guarded pipeline.
- Not the link-local range, where cloud platforms keep a machine's own credentials.
- Private networks are allowed, because that is where the receiving product usually is.

PBI-Ops follows no redirect and checks the address it is really connecting to.

For development, `Webhooks__AllowHttp=true` allows `http://` and `Webhooks__AllowLoopback=true` allows the server's own machine.
