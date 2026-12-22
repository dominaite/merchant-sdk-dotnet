# Dominaite.MerchantSdk

Server-side .NET client for the Dominaite merchant API. One call from your backend opens a
hosted checkout session; a two-line script tag renders the payment widget on your page. Card
details go straight from your customer's browser into the payment widget - they never touch your
server, which keeps your PCI scope minimal (SAQ A).

Targets `net8.0` (so it runs on .NET 8, 9 and 10). Zero runtime NuGet dependencies:
`System.Text.Json` and `HMACSHA256` are both in-box.

## Install

```sh
dotnet add package Dominaite.MerchantSdk
```

Upgrading from 0.x: see [CHANGELOG.md](CHANGELOG.md). The idempotency key is now required.

To work on the SDK itself:

```sh
dotnet build
dotnet test          # includes the offline signing and webhook vectors
```

## Credentials

You get two values from the Dominaite dashboard, **Website integration** tab, when you generate
an API key (shown once - store them like passwords):

- `dmk_...` - your API key id. Identifies you; not secret by itself.
- `dms_...` - your API secret. Server-side only: environment variable, or a secret store. Never
  in a browser, never in git, never in logs.

Every request is signed with the secret (HMAC-SHA256) and timestamped. Keep your server clock on
NTP - signatures older than 5 minutes are rejected with `TIMESTAMP_OUT_OF_RANGE`.

If the key has an IP allowlist, calls from anywhere else fail with `IP_NOT_ALLOWED`. The allowlist
is managed on the same dashboard tab.

A key has scopes, fixed when the key is issued. A payments key (`payments`) makes the payment,
refund and subscription calls. A register key (a terminal key) holds `terminal-payments` alone. It
makes the three terminal payment calls (`CreateTerminalPaymentAsync`, `GetTerminalPaymentAsync`
and `WaitForTerminalPaymentAsync`), `PingAsync`, `GetIntegrationContractAsync` and the three
refund calls (`CreateRefundAsync`, `GetRefundAsync` and `ListRefundsAsync`). Every other route
answers it 403 `INSUFFICIENT_SCOPE`. See [Register payments](#register-payments-terminal-payments).

A reporting key holds `transactions:read`, `webhooks:manage` or
both, and never `payments`. It is a second key next to the payments key. It is for the whole
account, and it cannot be bound to a storefront. If your dashboard has no reporting key section, ask
Dominaite support for the key. Every key can call `PingAsync` and `GetIntegrationContractAsync`. A
call without the scope it needs throws `DominaitePermissionException` with code
`INSUFFICIENT_SCOPE`. A payments key always gets HTTP 403 `INSUFFICIENT_SCOPE` on the webhook
endpoint methods and `ListTransactionsAsync`.

`DominaiteClient.ToString()` redacts the secret, and so does its debugger display, so a logged
client object cannot leak it. The same goes for `CheckoutSession.ToString()` and the session's
`CashierToken`.

## What we switch on for your account

| What | Without it | How you get it |
|---|---|---|
| Stored-card charges | `ChargePaymentMethodAsync` answers 503 `PAYMENT_METHOD_CHARGES_DISABLED`. | Ask Dominaite support. The dashboard has no switch. |
| Subscription sessions | `CreateCheckoutSessionAsync` with `AgreementId` answers `success: false` with `SUBSCRIPTIONS_NOT_ENABLED`. | Ask Dominaite support. The dashboard has no switch. |
| Scheduled charges | The platform runs no scheduled charge and no retry, even when the subscription session works. | Ask Dominaite support. The dashboard has no switch. |
| Verify-only sessions | `CreateCheckoutSessionAsync` with `VerifyOnly` answers 403 `VERIFY_ONLY_NOT_ENABLED`. | Ask Dominaite support. The dashboard has no switch. |
| Terminal payments | `CreateTerminalPaymentAsync` answers 403 `TERMINAL_PAYMENTS_NOT_ENABLED`, thrown as `DominaitePermissionException`. | An Owner or Admin of your account switches them on per location, in the location's settings. See [Register payments](#register-payments-terminal-payments). |
| Card fields | See [Card fields](#card-fields). | They are enabled per merchant on request: ask Dominaite support. |
| Reporting key | A payments key always gets HTTP 403 `INSUFFICIENT_SCOPE` on the webhook endpoint methods and `ListTransactionsAsync`. | See [Credentials](#credentials). |

## Environments

| Environment | Base URL |
|---|---|
| Sandbox | `https://api.staging.dominaite.com/payments` (`DominaiteClient.SandboxBaseUrl`) |
| Production | `https://api.dominaite.com/payments` (`DominaiteClient.ProductionBaseUrl`) |

The base URL is required: there is no default. A missing, empty or whitespace-only `BaseUrl`
throws `DominaiteValidationException` when you build the client. `DominaiteClient.DefaultBaseUrl`
is removed in 0.6.0. Use `DominaiteClient.ProductionBaseUrl`. **A sandbox key against
production is a guaranteed `INVALID_API_KEY`** - keys are issued per environment.

The base URL's own prefix is never part of the signed path: on production you POST to
`https://api.dominaite.com/payments/merchant-api/checkout/sessions` but you sign
`/merchant-api/checkout/sessions`.

## Quickstart

```sh
export DOMINAITE_KEY_ID=dmk_...      # Website integration tab
export DOMINAITE_SECRET=dms_...      # shown once when you generated the key
# Required. The sandbox, or https://api.dominaite.com/payments for production:
export DOMINAITE_BASE_URL=https://api.staging.dominaite.com/payments
```

```csharp
using Dominaite.MerchantSdk;

using var client = new DominaiteClient(
    Environment.GetEnvironmentVariable("DOMINAITE_KEY_ID")!,
    Environment.GetEnvironmentVariable("DOMINAITE_SECRET")!,
    new DominaiteClientOptions
    {
        // Required. An unset variable is null, and the constructor throws on it.
        BaseUrl = Environment.GetEnvironmentVariable("DOMINAITE_BASE_URL"),
    });

// First live call: proves key, secret, signing and clock without creating anything.
var ping = await client.PingAsync();
Console.WriteLine($"merchant {ping.MerchantId}, clock skew {ping.ClockSkewSeconds}s");

var session = await client.CreateCheckoutSessionAsync(new CheckoutSessionRequest
{
    Amount = 2500, // 2500 = 25.00 EUR, always MINOR units
    Currency = "EUR",
    OrderReference = "order-1042",
    Customer = new Customer { FirstName = "Ana", Email = "ana@example.com" },

    // Required. Same order + same amount = same key, so a reload or a retry replays this session.
    IdempotencyKey = IdempotencyKeys.ForOrder("checkout", "order-1042", 2500, "EUR"),
});

// Store session.TransactionId against your order, then hand CashierKey and CashierToken to the
// page that renders the widget.
```

`Customer` is optional. Send what your checkout already collected: name, email, phone and the
billing address (`Address`, `City`, `PostalCode`, and `State` for the United States, Canada and
Australia). The widget does not ask the payer for a field that you send.

To hide payer fields that you do not have, list them in `SkipPayerFields`:

```csharp
SkipPayerFields = ["phone", "address", "city", "postalCode", "state"],
```

Allowed values: `firstName`, `lastName`, `phone`, `address`, `city`, `postalCode`, `state`. The SDK
sends the list as you give it and does not check it. Any other value is a 400 `INVALID_SELECTION`
on `skipPayerFields`. Email cannot be skipped on a card payment: send `Customer.Email`, or the
widget asks for it. With all seven listed and `Customer.Email` sent, the widget asks only for the
card. Card fields never ask for these. Null is omitted from the body.

A runnable version is in `examples/CreateSession`, using the same three environment variables:

```sh
dotnet run --project examples/CreateSession
```

Render the widget with the two cashier values:

```html
<div id="checkout">
  <script src="https://bp-checkout.dominaite.com/v2/launcher"
          data-cashier-key="CASHIER_KEY_FROM_SESSION"
          data-cashier-token="CASHIER_TOKEN_FROM_SESSION"></script>
</div>
```

The launcher renders the form where the script tag sits, so keep the script inside your container.
`CashierKey` and `CashierToken` are per-payment session values, not credentials - but HTML-escape
them when you template them into the page, and **never log the token**.

### Then find out whether it got paid

Opening the session is half the integration. The widget runs in your customer's browser, so your
server does not learn the outcome from the call above - something has to tell it.

Register a webhook endpoint, verify every delivery with `Webhooks.Verify`, and fulfil the order
when `payment.succeeded` arrives. See [Webhooks](#webhooks). If you cannot receive inbound
requests yet, poll `GetStatusAsync` instead and move to webhooks when you can.

Either way, keep a reconciliation sweep. Webhooks are the fast path, not the guarantee.

## Verify your signing before your first live call

Run `dotnet test` before you touch the live API. The SDK signs for you, but the recipe is pinned by
offline known-answer vectors shared with the gateway and the dashboard, and the suite reproduces
them byte-for-byte. If any fails, nothing else matters - every live call would come back
`INVALID_SIGNATURE`.

`RequestSigner.Sign` is public so you can pin the recipe in your own suite, or debug an
`INVALID_SIGNATURE` without reading this SDK's source:

```csharp
var signature = RequestSigner.Sign(new SignatureInput
{
    Secret = "dms_...",
    Timestamp = "1755302400",                                 // unix SECONDS
    Method = "POST",
    Path = "/merchant-api/checkout/sessions",       // path only, no host
    IdempotencyKey = "00000000-0000-4000-8000-000000000001",   // "" for GET
    Body = """{"amount":2500,"currency":"EUR","orderReference":"order-1042"}""", // "" for GET
});
// "8f5fba0b29a8eea81b76a0e6d7119e79ec68f586910f77713b045652e5ce9b74"
```

The signed payload is five lines:
`"{timestamp}\n{METHOD}\n{path}\n{idempotencyKey}\n{sha256hex(body)}"`, signed as lowercase hex
HMAC-SHA256 with your secret, UTF-8 throughout. Two things to get right:

- GET signs an EMPTY idempotency key and an EMPTY body, and sends no `Idempotency-Key` header.
  The payload is still five lines.
- The signed path never includes the base URL's own prefix.

The body is serialized exactly once: the bytes that are hashed are the bytes that are sent, which
is what keeps a non-ASCII payer name from producing a signature over one encoding and a request
over another.

## Ping before your first mint

```csharp
var ping = await client.PingAsync();
```

`PingAsync` is a GET that creates nothing and reads nothing. It returns `Pong`, your `MerchantId`,
`ServerTime`, `ServerUnixTime` and `ClockSkewSeconds` (server time minus your `X-Timestamp`). If
the absolute skew creeps toward 300, fix NTP now - requests start failing at 300.

Only after ping returns should you mint your first session. A 401 there means key id, secret, or
signing; a 503 means retry later. Never both at once.

## Client options

`new DominaiteClient(keyId, secret, new DominaiteClientOptions { BaseUrl = ... })` gives you a
client on that base URL with a 45s timeout. `DominaiteClientOptions` takes:

| Option | What |
|---|---|
| `BaseUrl` | Required. `DominaiteClient.SandboxBaseUrl` or `DominaiteClient.ProductionBaseUrl`, or your own value. Missing, empty or whitespace throws `DominaiteValidationException`. Must be `https://`; `http://` only for localhost, 127.0.0.1 and ::1. |
| `Timeout` | Timeout for one attempt. Defaults to 45s (serverless cold starts can take 10+s). The limit applies to each attempt, a terminal payment read with wait seconds uses at least the wait plus 10 seconds for that attempt, and an `HttpClient` you pass keeps its own `Timeout`, which can then cut a long poll. With retries, one call can take up to (`MaxRetries` + 1) x `Timeout`, plus the waits between attempts. |
| `MaxRetries` | How many times a failed call is sent again. Defaults to 2; 0 sends every call once. Negative throws `DominaiteValidationException`. See [Automatic retries](#automatic-retries). |
| `UserAgentSuffix` | Appends your identifier to the SDK's User-Agent after one space, which helps when support reads the access logs. The SDK sends `dominaite-dotnet/0.6.0 (dotnet 8.0.11) <suffix>`. A control character in the suffix throws `DominaiteValidationException`. |
| `OnWarning` | Your `Action<string>` for the SDK's warnings. Defaults to `Trace.TraceWarning`. See [Logging and warnings](#logging-and-warnings). |
| `OnDebug` | Your `Action<string>` for the debug log. Off when null, the default. |
| `HttpClient` | Your own client, for a proxy-aware or factory-managed transport. The SDK will not dispose it, and it overrides `Timeout`: its own `HttpClient.Timeout` applies, and it can cut a terminal payment long poll (set it to at least 35 seconds). Configure its handler with `AllowAutoRedirect = false`. |

One client per process is the normal shape - it owns an `HttpClient` and its connection pool.

The client the SDK builds for itself never follows redirects, and any 3xx is treated as a hard,
non-retryable error. The Dominaite API never redirects, so a 3xx means something in front of it is
answering, and following it would replay your signed request at whatever host the redirect names.

## Logging and warnings

The SDK writes nothing by itself except warnings, and it has no logging dependency. Pass
callbacks to route both into your own logger:

```csharp
using var client = new DominaiteClient(keyId, secret, new DominaiteClientOptions
{
    BaseUrl = DominaiteClient.SandboxBaseUrl,
    OnWarning = message => logger.LogWarning("{Message}", message),
    OnDebug = line => logger.LogDebug("{Line}", line),   // leave null in production
});
```

- **Warnings** go to `OnWarning`, or to `Trace.TraceWarning` when you set none:
  - the API's `Dominaite-Sdk-Notice` response header, which says this SDK version is old.
    You get it once per distinct notice per client, for example
    `dominaite-dotnet 0.6.0 is deprecated; upgrade to 0.7.0 (sunset 2027-01-31). https://...`.
    The SDK reads it on every response, errors included. No header means no warning.
  - each automatic retry, with the call, the reason and the attempt, for example
    `dominaite-dotnet: retrying POST /merchant-api/payment-methods/pm_.../charges after DominaiteTransportException (attempt 2 of 3)`.
  - a `PingAsync` clock skew over 60 seconds. Requests fail at 300.
- **Debug** is off by default. Set `OnDebug` and you get one line per request, so a retried call
  writes one line per attempt:
  `dominaite-dotnet: POST /merchant-api/checkout/sessions 200 182ms request_id=... idempotency_key=...`.
  That is the method, the signed path, the status (`error` for a network failure), the time,
  the request id when the API sent one (the `Dominaite-Request-Id` header, else the body's
  `metadata.requestId`), and the idempotency key when the call had one. Give support the request
  id to find a call. Every result and every `DominaiteException` carries the same id as
  `RequestId`.
- **Never logged**: the secret, the signature, the cashier token, query strings, and request or
  response bodies.
- An exception thrown by your callback is dropped. It never fails the call.

## Amounts are minor units

`Amount` is always an integer in the currency's minor unit: `2500` is 25.00 EUR. The property is a
`long`, so a decimal will not compile; non-positive values are rejected before anything reaches the
network. The amount is locked server-side - what you pass here is what gets charged, and nothing in
the browser can change it. Compute it from your own catalog, never from the request body your page
sent you.

The minor-unit exponent depends on the currency: EUR has 2 decimals, JPY has 0 (so `2500` is
JPY 2,500), KWD has 3. **HUF has 0 on the Dominaite gateway** (whole forints, so `1500` is 1,500
HUF), which is not ISO 4217's 2. Never hardcode a x100 conversion. `MinorUnits` does it for you,
with the gateway's exponents:

```csharp
long amount = MinorUnits.From(0.30m, "EUR");     // 30
long yen = MinorUnits.From(2500m, "JPY");        // 2500
int decimals = MinorUnits.Exponent("KWD");       // 3
```

It takes `decimal`, never `double` (`0.1 + 0.2` in floating point is not `0.3`). A price written
with more decimals than the currency has throws `DominaiteValidationException` instead of being
rounded, even when the extra digits are zeros (`25.000m` EUR, `2500.00m` JPY), and so does a
negative price. ISK, KRW, OMR, JOD and TND throw as not supported: the gateway and ISO 4217
disagree on them, and a wrong guess is a silent 100x or 10x charge. Any other currency the SDK has
no exponent for throws too. `MinorUnits.Currencies` lists the ones it knows: EUR, USD, GBP, CAD,
AUD, CHF, BGN, RON, PLN, CZK, SEK, DKK, NOK (2), JPY, HUF (0), BHD, KWD (3).

## Retries and double-charges

Every `CreateCheckoutSessionAsync` and `ChargePaymentMethodAsync` call needs an idempotency key,
and the SDK never makes one up: a null or blank `IdempotencyKey` throws
`DominaiteValidationException` before anything is sent. Derive the key from the order:

```csharp
var key = IdempotencyKeys.ForOrder("checkout", order.Id, amountMinor, "EUR");
// "checkout-order-1042-2500-EUR"
```

The key is `{scope}-{orderId}-{amountMinor}-{CURRENCY}`. The same order at the same amount always
gives the same key, so a page reload, a back button or a retried POST replays the session that
already exists instead of opening a second payment. A changed amount or currency gives a new key,
which is what the gateway wants: a reused key with a different amount is refused as
`IDEMPOTENCY_KEY_REUSED`. Use a different scope per kind of call (`checkout` for sessions,
`charge` for stored-card charges). The key is checked against the same rules as one you build
yourself: 1 to 100 characters, visible ASCII only (`!` to `~`, so no spaces and no non-ASCII order
ids).

### Automatic retries

The client retries a failed call by itself, up to `MaxRetries` times (default 2), with the SAME
idempotency key, path and body on every attempt. Each attempt gets a fresh timestamp and so a
fresh signature. Before retry n (counting from 0) the client waits a random time between 0 and
500ms x 2^n, capped at 8 seconds (full jitter). Set `MaxRetries = 0` to turn this off and run your
own loop.

| | Retried automatically |
|---|---|
| Calls | Every GET, and every POST that carries an idempotency key: session create, charge, refund, plan create, agreement create. |
| Failures | Transport failures (network errors, timeouts, a 5xx with no typed meaning on the route, `MERCHANT_API_UNAVAILABLE` included) and `PAYMENT_PROCESSING_UNAVAILABLE`. |
| Never | `CreateWebhookEndpointAsync`, whatever `MaxRetries` says: only the first answer carries the signing secret, so a replay after a lost answer would come back without it. Every PATCH and DELETE (plan update, plan delete, agreement cancel, revoke, webhook delete). A 429: wait `RetryAfter`, then call again with the same key. The typed charge outcomes (`CHARGE_OUTCOME_UNKNOWN`, `CHARGE_FAILED`, `PAYMENT_METHOD_CHARGES_DISABLED`): they are answers, not outages. Every other 4xx and refusal. |

`Timeout` is per attempt. With the defaults, one call can take up to 3 x 45s plus the waits
between attempts before it throws. Lower `Timeout` or `MaxRetries` if a caller is waiting on it.
When every attempt fails, you get the last error.

`IsRetryable` on a `DominaiteException` is a wider question: can a retry with the same key
succeed later? It is also true for `DUPLICATE_REQUEST` on a charge or a refund and for
`REFUND_NOT_FOUND`. The client does not retry those on its own: they need a wait that only you
can judge. Retry them yourself, after a short wait, with the same key.

`CreateCheckoutSessionWithRetryAsync` is deprecated. It still works, as a thin wrapper over the
same policy: `RetryOptions.Attempts` and `BaseDelay` replace the client's values for that call, and
the two do not stack. Use `CreateCheckoutSessionAsync` instead.

Reusing the key is what makes the retry safe: a retried key never opens a second payment. A clean
replay of a session that is still open returns the ORIGINAL session, same `TransactionId` and
cashier values, as an ordinary success. That is what makes a reload or a back button safe. When the
earlier attempt has moved on, the replay is a refusal naming the transaction it collided with:
`ALREADY_PROCESSED` if its payment took money, `PRIOR_ATTEMPT_FAILED` if it ended unpaid, and
`DUPLICATE_REQUEST` while it is still unfinished but its session cannot be handed back (a
concurrent attempt still writing it, for example). So a retry after a timeout either succeeds,
with a new session or the original one, or hands you the transaction id to read back with
`GetStatusAsync`:

```csharp
try
{
    var session = await client.CreateCheckoutSessionAsync(request);
}
catch (DominaiteRefusalException error) when (error.TransactionId is { } collided)
{
    var status = await client.GetStatusAsync(collided);
    // Now you know what the earlier attempt actually did.
}
```

`TransactionId` is null when the API did not name one (a concurrent-race `DUPLICATE_REQUEST` knows
the key is taken but not yet by which row), so check it rather than assuming.

One replay is not a refusal at all. A session that expired unpaid is superseded: from a few
minutes past its expiry, re-POSTing the same key returns an ordinary success with a fresh session
(new `TransactionId`, same key), so a customer who comes back late just pays. Keep the
order-derived key for the life of the order to keep that path open. The band is not endless - once
the platform has independently closed the attempt (about an hour past expiry), the replay answers
`PRIOR_ATTEMPT_FAILED` and the key is spent; reconcile with `GetStatusAsync` and use a fresh key.

**Cart changed = new session, new idempotency key.** There is no session-update call: if the
order's amount or contents change after a session exists, abandon it and mint a fresh session with
a fresh key. Reusing the old key with a new amount is rejected as `IDEMPOTENCY_KEY_REUSED` by
design.

## Sessions expire

A session is valid for about 2 hours. If the payer comes back later, create a new one. Before
re-rendering the widget for a stored session, read the status first: a completed session's widget
shows "session is closed or expired", which reads as an error to someone who just paid.

## Card fields

Card fields put the card form in your own page instead of the hosted widget. They are enabled
per merchant on request: ask Dominaite support. On an account without them, `Fields` throws a
`DominaiteApiException` with `HttpStatus` 400 and `Code` `INVALID_SELECTION`.

Ask for them when you create the session:

```csharp
var session = await client.CreateCheckoutSessionAsync(new CheckoutSessionRequest
{
    Amount = 2500,
    Currency = "EUR",
    OrderReference = "order-1042",
    Integration = CheckoutIntegrations.Fields, // null = CheckoutIntegrations.Widget
    IdempotencyKey = IdempotencyKeys.ForOrder("checkout", "order-1042", 2500, "EUR"),
});
```

`session.Integration` echoes what the session was created for. A fields session also carries
`ClientSecret`, the browser credential for that one session. Hand `TransactionId`,
`Integration`, `CashierKey`, `CashierToken` and `ClientSecret` to the payment page, escaped like
any templated value, and never log the secret. `Integration` is part of the idempotency
identity: the same key with a different integration is `IDEMPOTENCY_KEY_REUSED`.

```html
<div id="checkout"></div>
<script src="https://pay.dominaite.com/v1/checkout.js"></script>
<script>
  const checkout = Dominaite.checkout({
    transactionId: "TRANSACTION_ID_FROM_SESSION",
    integration: "fields",
    cashierKey: "CASHIER_KEY_FROM_SESSION",
    cashierToken: "CASHIER_TOKEN_FROM_SESSION",
    clientSecret: "CLIENT_SECRET_FROM_SESSION",
  })
  checkout.on("success", () => { /* show the thank-you screen */ })
  checkout.mount("#checkout")
</script>
```

Browser events are for the payer's screen only. Mark the order paid only from the
`payment.succeeded` webhook or a `GetStatusAsync` read, exactly as with the widget.

## Stored payment methods (recurring)

A session can ask the payer to save their card for later. Set `SaveCard = true` on the request;
nothing else about the session changes, and a request that never sets it sends the exact same
bytes as before (null is omitted, not sent as `false`).

```csharp
var session = await client.CreateCheckoutSessionAsync(new CheckoutSessionRequest
{
    Amount = 2500,
    Currency = "EUR",
    OrderReference = "order-1042",
    SaveCard = true,
    IdempotencyKey = IdempotencyKeys.ForOrder("checkout", "order-1042", 2500, "EUR"),
});
```

`SaveCard = true` says the cardholder agreed on your page, so the checkout's own save-card
checkbox is pre-ticked and hidden. `SaveCard = false` makes a one-off payment and hides that
checkbox, so the payer is never offered card saving. Leave it null for a one-off payment where the
checkout shows the checkbox. It is forced on when `AgreementId` is set.

Once that session is paid, `GetStatusAsync` carries a `StoredPaymentMethod`: an id, the brand,
the last four digits, the expiry and a status (`active`, `revoked`, `expired` or `retired`).
`retired` means the platform stopped the card on its own; `RetiredReason` says why
(`hard_decline`, `chargeback` or `source_sale_reversed`). Persist the id against your customer. The full card number never reaches the SDK, and the provider token behind
the id never leaves the gateway. `Brand`, `Last4` and the expiry are nullable: the gateway omits
them when the provider did not report them. This is not `PaymentMethod` (the string category of
how the payer paid), see Status polling.

```csharp
var status = await client.GetStatusAsync(session.TransactionId);
if (status.StoredPaymentMethod is { IsChargeable: true } method)
{
    await StoreForCustomerAsync(customerId, method.Id); // pm_...
}
```

Charge the stored card later, off-session, with `ChargePaymentMethodAsync`. The call takes the
same amount, currency and order reference as a session, and an idempotency key that is required
and signed exactly like `CreateCheckoutSessionAsync`. Send the same key when you retry.

We switch stored-card charges on per account. Until then `ChargePaymentMethodAsync` throws
`DominaiteChargeException` with code `PAYMENT_METHOD_CHARGES_DISABLED` (HTTP 503). We also send
this code when we pause charges for a short time. The code is the same in both cases. If we never
switched stored-card charges on for your account, a retry does not help: ask Dominaite support. If
they are on, retry later with the same idempotency key.

```csharp
try
{
    var charge = await client.ChargePaymentMethodAsync(methodId, new ChargeRequest
    {
        Amount = 2500,
        Currency = "EUR",
        OrderReference = "order-1043",
        Description = "Monthly plan",
        IdempotencyKey = IdempotencyKeys.ForOrder("charge", "order-1043", 2500, "EUR"),
    });

    switch (charge.Status)
    {
        case ChargeStatuses.Succeeded:
            await MarkPaidAsync(charge.TransactionId);
            break;
        case ChargeStatuses.Pending:
            await PollLaterAsync(charge.TransactionId); // not terminal
            break;
        case ChargeStatuses.Cancelled:
            break; // nothing moved
        default:
            switch (charge.DeclineClass)
            {
                case DeclineClasses.Hard: await StopChargingAsync(methodId); break;   // never retry
                case DeclineClasses.SoftFunds: await RetryInAFewDaysAsync(); break;
                case DeclineClasses.SoftScaRequired: await BringThePayerBackAsync(); break; // needs a session
                default: await RetryLaterAsync(); break;                              // soft_other, or no class
            }

            break;
    }
}
catch (DominaiteChargeException error)
{
    switch (error.Code)
    {
        // The provider gave no verdict: the charge MAY have happened. Poll the transaction
        // (or wait for the webhook); never retry under a new key.
        case ChargeErrorCodes.ChargeOutcomeUnknown:
            await PollLaterAsync(error.TransactionId!);
            break;
        case ChargeErrorCodes.PaymentMethodNotActive:
            await AskForAnotherCardAsync();
            break;
        // Nothing was charged. The code is the same in both cases. If we never switched
        // stored-card charges on for your account, a retry does not help: ask Dominaite support.
        // If they are on, retry later with the SAME key.
        case ChargeErrorCodes.PaymentMethodChargesDisabled:
            await AlertOpsAsync();
            break;
        // Nothing was charged; retry later with the SAME key (error.IdempotencyKey).
        // error.IsRetryable is true for both. The client already retried
        // PAYMENT_PROCESSING_UNAVAILABLE MaxRetries times before it threw.
        case ChargeErrorCodes.DuplicateRequest:
        case ChargeErrorCodes.PaymentProcessingUnavailable:
            await RetryLaterAsync();
            break;
        default: // CHARGE_FAILED, IDEMPOTENCY_KEY_REUSED
            throw;
    }
}
```

`ChargePaymentMethodAsync` returns for HTTP 201 and for HTTP 402 alike. A decline is a result,
not an exception: the 402 charge has `Status == "failed"`, the provider's `DeclineCode` and a
`DeclineClass` (`hard`, `soft_funds`, `soft_sca_required` or `soft_other`). `DeclineClass` can be
null, for example when nobody declined the payment. The provider can refine the class later. Then
`GetStatusAsync` carries the new class, and `charge.failed` arrives once more with it: keep the
latest one. `IsPaid` and `IsTerminal` read the same way they do on a session status; `pending` is
the one status that is not terminal.

`DominaiteChargeException` is the gateway answering with an error code instead of a charge, for
example HTTP 404 (`PAYMENT_METHOD_NOT_FOUND`), 409 (`PAYMENT_METHOD_NOT_ACTIVE`,
`DUPLICATE_REQUEST`), 422 (`IDEMPOTENCY_KEY_REUSED`), 502 (`CHARGE_OUTCOME_UNKNOWN`,
`CHARGE_FAILED`) or 503 (`PAYMENT_METHOD_CHARGES_DISABLED`, `PAYMENT_PROCESSING_UNAVAILABLE`).
`ChargeErrorCodes.All` lists every code, the agreement and cap codes included. The exception keeps `HttpStatus`, `Code`, the gateway's message, the
`IdempotencyKey` to reuse, and the charge row on `Charge` when the gateway attached one (always
for `CHARGE_OUTCOME_UNKNOWN`, whose `TransactionId` is what you poll). A 400 stays the plain
`DominaiteApiException`. A 5xx whose code is not in `ChargeErrorCodes.All` (a proxy's HTML page,
or `INTERNAL_ERROR`) is a `DominaiteTransportException` that keeps the code.

`RevokePaymentMethodAsync` drops the card: the gateway deletes the saved credential at the
provider and marks the method `revoked`, and any later charge on it is refused with
`PAYMENT_METHOD_NOT_ACTIVE`. It is a signed `DELETE` with an empty key and an empty body (the same
recipe as GET) and resolves on HTTP 204, again on an already revoked method. When the gateway
refuses, nothing changed and you get `DominaiteRevokeException` with the code:
`MERCHANT_API_UNAVAILABLE` (503, retry later) or `UPSTREAM_CONTRACT_ERROR` (502, contact support
with the id). Any other 5xx is a `DominaiteTransportException` that keeps the code. A 404 is the
plain `DominaiteApiException` with code `VALIDATION_ERROR`. A revoke is a DELETE, so the client
never retries it on its own.

```csharp
try
{
    await client.RevokePaymentMethodAsync(methodId);
}
catch (DominaiteRevokeException error) when (error.Code == RevokeErrorCodes.MerchantApiUnavailable)
{
    await RetryLaterAsync();
}
```

Both routes are pinned by known-answer vectors in `SigningVectorTests` next to the session ones,
shared byte-for-byte with the gateway: the charge vector signs
`POST /merchant-api/payment-methods/pm_0123456789abcdef0123456789abcdef/charges` with key
`00000000-0000-4000-8000-000000000003` and body
`{"amount":2500,"currency":"EUR","orderReference":"order-1043"}`, the revoke vector signs the
`DELETE` with nothing else.

## Verify a card without a payment

A verify-only session saves the payer's card and takes no money. Set `VerifyOnly = true` and leave
`Amount` at 0: the platform sets the verification amount, and the SDK refuses any other amount
before sending. The checkout places a small authorization to check the card, saves the card, and
then releases the authorization.

```csharp
var session = await client.CreateCheckoutSessionAsync(new CheckoutSessionRequest
{
    Currency = "EUR",
    OrderReference = "card-check-42",
    VerifyOnly = true,
    IdempotencyKey = "verify-card-check-42-EUR", // ForOrder needs an amount above 0
});
```

Verify-only is off by default. We switch it on for your account. Until then the create call throws
`DominaitePermissionException` with code `VERIFY_ONLY_NOT_ENABLED`.

The status read has `VerifyOnly == true`. `Status` stays the plain transaction status:
`requires_capture` when the card is checked, then `cancelled` when the authorization is released.
A non-null `StoredPaymentMethod` means that the card is verified. The session sends
`verification.succeeded` or `verification.failed`, never `payment.*` events.

## Subscriptions

A plan is a price that you bill every period. An agreement subscribes one of your customers to a
plan. With scheduled charges on, the platform charges the stored card every period. These calls
need a payments key.

1. Create a plan with `CreatePlanAsync`. Its amount, currency and interval cannot change later.
2. Create an agreement with `CreateAgreementAsync`. It starts `pending`, and nothing is charged.
3. Create a checkout session with `AgreementId` and `Consent`. The paid session saves the card and
   activates the agreement.
4. Follow the agreement with the `agreement.*` and `charge.*` webhooks.

```csharp
var plan = await client.CreatePlanAsync(new CreatePlanRequest
{
    Name = "Pro monthly",
    Amount = 2500,
    Currency = "EUR",
    IntervalUnit = IntervalUnits.Month,
    IdempotencyKey = "plan-pro-monthly-2500-EUR",
});

var agreement = await client.CreateAgreementAsync(new CreateAgreementRequest
{
    PlanId = plan.Id,
    CustomerReference = "cust-42",
    IdempotencyKey = "subscription-cust-42-pro",
});

var contract = await client.GetIntegrationContractAsync();
var session = await client.CreateCheckoutSessionAsync(new CheckoutSessionRequest
{
    Amount = 2500,
    Currency = "EUR",
    OrderReference = "sub-42-1",
    AgreementId = agreement.Id,
    Consent = new AgreementConsent
    {
        TextVersion = contract.Recurring!.ConsentTextVersions[0], // the wording your page shows
        AcceptedAt = acceptedAt,
        Ip = payerIp,
    },
    IdempotencyKey = IdempotencyKeys.ForOrder("checkout", "sub-42-1", 2500, "EUR"),
});
```

Subscription sessions are off until we switch them on for your account. Until then you can create
plans and agreements, but the subscription session throws `DominaiteRefusalException` with code
`SUBSCRIPTIONS_NOT_ENABLED`. The agreement stays `pending`. Scheduled charges are a second switch.
Without it the platform runs no scheduled charge and no retry, even when the subscription session
works. Ask Dominaite support for both switches.

`ListPlansAsync`, `GetPlanAsync`, `UpdatePlanAsync` and `DeletePlanAsync` manage your plans.
`UpdatePlanAsync` changes only the name, the trial days and the cancel page. `DeletePlanAsync`
archives the plan: it takes no new agreements, and the agreements on it continue.
`GetAgreementAsync` reads an agreement, and `CancelAgreementAsync` cancels it. The platform never
cancels an agreement on its own. A refused call throws `DominaiteApiException` with a `Code`, for
example `PLAN_NOT_FOUND`, `PLAN_NOT_ACTIVE` or `AGREEMENT_ENDED`.

## Register payments (terminal payments)

Your register can ask one of your card terminals to take a card payment. The register creates the
request, the Dominaite POS app on the terminal takes it, and the customer pays on the terminal.
These calls need a register key (a terminal key) with the `terminal-payments` scope. That key can
call only the terminal payment calls, plus `PingAsync`, `GetIntegrationContractAsync` and the three
refund calls (see [Refunds](#refunds)). A payments key gets 403 `INSUFFICIENT_SCOPE` on the
terminal payment calls.

```sh
export DOMINAITE_TERMINAL_KEY_ID=dmk_...
export DOMINAITE_TERMINAL_SECRET=dms_...
export DOMINAITE_BASE_URL=https://api.staging.dominaite.com/payments
```

```csharp
using var client = new DominaiteClient(
    Environment.GetEnvironmentVariable("DOMINAITE_TERMINAL_KEY_ID")!,
    Environment.GetEnvironmentVariable("DOMINAITE_TERMINAL_SECRET")!,
    new DominaiteClientOptions { BaseUrl = Environment.GetEnvironmentVariable("DOMINAITE_BASE_URL") });

try
{
    var payment = await client.CreateTerminalPaymentAsync(new TerminalPaymentRequest
    {
        Tid = "T0001234",           // the TID you see on the terminal
        Amount = 10100,             // minor units: 101.00 EUR
        Currency = "EUR",
        Reference = "receipt-1042", // optional, your own reference
        // The order id carries the attempt: receipt-1042-a1 is attempt 1 of this sale.
        IdempotencyKey = IdempotencyKeys.ForOrder("terminal", "receipt-1042-a1", 10100, "EUR"),
    });

    // Reads again and again (25 second long polls) until the status is final.
    var result = await client.WaitForTerminalPaymentAsync(payment.Id);

    switch (result.Status)
    {
        case TerminalPaymentStatuses.Approved:
            // Paid. result.Result can have the card scheme and the masked card number.
            // result.Transaction is the payment record. It can arrive later than the status:
            // read the payment again with GetTerminalPaymentAsync(payment.Id).
            break;
        case TerminalPaymentStatuses.Declined:  // the terminal reported no charge
        case TerminalPaymentStatuses.Expired:   // no app took the request within 90 seconds
        case TerminalPaymentStatuses.Cancelled: // no app took the request, and none can take it now
            // Read result.Transaction before you take another payment: a payment record
            // that shows a charge wins. A new attempt needs a NEW idempotency key: the next number, receipt-1042-a2.
            // result.CancelReason holds the code the create answered, when the gateway sent one.
            break;
        case TerminalPaymentStatuses.Unknown:
            // The terminal may have charged the card. Do NOT charge again by any other way.
            // Read the payment again later with GetTerminalPaymentAsync(payment.Id).
            break;
        default:
            // The time limit passed first, or a status this SDK does not know: not final.
            break;
    }
}
catch (DominaiteTerminalPaymentException error) when (error.Code == TerminalPaymentErrorCodes.TerminalBusy)
{
    // Another request is on this terminal. Retry with the SAME key once it ended.
}
```

The three calls:

- `CreateTerminalPaymentAsync(TerminalPaymentRequest)` answers the new payment in status `pending`
  (HTTP 201). The idempotency key is required and signed. Derive it from your sale and its attempt number, never at random per call. A retry of the same attempt (network error, 5xx) sends the same key. A new attempt uses the next number. Store the attempt count with the sale, so a crash cannot reuse or skip one. The same key with the same body answers the same payment (HTTP 200) and never starts a
  second one, so the client retries this call after a network failure or a 5xx. The exception is
  a 503 `IDENTITY_UNAVAILABLE`: it is the route's own answer, the client never sends it again,
  and a new attempt needs a new key. A new key always starts a new payment.
  `TerminalPayment.CancelReason` is set on a cancelled payment only. After `TERMINAL_PAYMENT_DEVICE_OFFLINE` or
  `IDENTITY_UNAVAILABLE`, start again with a new idempotency key. After `TERMINAL_PAYMENT_NO_DEVICE` or
  `TERMINAL_PAYMENT_MULTIPLE_DEVICES`, fix the terminal app first.
  `Transaction.Status` is the payment record's own status (`succeeded`, `failed`, ...), not a terminal
  payment status. Never compare it to `approved`.
  `Amount` is minor units, like a checkout session.
- `GetTerminalPaymentAsync(id, waitSeconds)` reads one payment. `waitSeconds` is a whole number
  from 0 to 25: the answer is held until the status is final, or until the wait ends. A call with
  `waitSeconds` is not cut by `DominaiteClientOptions.Timeout`: that attempt waits at least
  `waitSeconds` plus 10 seconds. This holds when the SDK builds its own `HttpClient`. If you pass
  your own, its `Timeout` applies: set it to at least 35 seconds, or to
  `Timeout.InfiniteTimeSpan`. Only a read carries `Transaction`, the linked payment record
  (`Transaction.Id` is the `data.transactionId` of the `payment.*` webhooks).
- `WaitForTerminalPaymentAsync(id, giveUpAfter, cancellationToken)` reads with the 25 second long
  poll until the status is final. The default limit is 400 seconds: the terminal app has 90
  seconds to take the request and 300 seconds for the result. The limit is checked between reads,
  so one read can run past it: a long poll holds up to 25 seconds, and the client's retries on a
  network error or a 5xx add more. If the limit passes first, it returns the last payment it
  read, and that status is not final. Cancelling the token ends the wait. An exception thrown
  here does not mean the payment failed: read the payment again, and never start a second one for
  the sale.

`Status` is one of `TerminalPaymentStatuses.All`: `pending`, `claimed`, or one of
`TerminalPaymentStatuses.Final`: `approved`, `declined`, `unknown`, `cancelled`, `expired`.
A final status is a result, not an exception, and the wait helper never throws for one. The
status is open: a value this SDK does not know comes back as sent, and counts as not final. Ask
`TerminalPayment.IsFinal`. These statuses are separate from the checkout statuses. Do not use
`CheckoutStatus.IsPaid` or `IsTerminal`, or `TransactionStatuses`, for a terminal payment
(`cancelled` is a status in both lists, with another meaning).

**`unknown` ends the wait, not the question about the money.** The terminal may have charged the
card and we do not know yet. Do not charge the customer again by any other way (another request,
another terminal, cash) until you know. Read the payment again later: it can still move to
`approved` or `declined`. `declined`, `expired` and `cancelled` say what the terminal reported.
They do not prove the card was not charged: if `Transaction` shows a charge, the payment record
wins. `Transaction` can arrive later than the status, so read the payment again.

When a route refuses the request, the SDK throws `DominaiteTerminalPaymentException` with `Code`,
`HttpStatus` and `IsRetryable`:

| `Code` | HTTP | What to do |
|---|---|---|
| `TERMINAL_BUSY` | 409 | Another request on this terminal is pending or claimed. Read your own earlier attempt, or retry with the **same** key once it ended, for at most 390 seconds. `IsRetryable` is true. |
| `TERMINAL_NOT_FOUND` | 404 | No terminal of yours with this TID, or at another location than your key. |
| `TERMINAL_NOT_IN_POS_MODE` | 409 | The terminal does not take payments from the Dominaite POS app. |
| `TERMINAL_PAYMENT_CURRENCY_MISMATCH` | 422 | The currency is not the one the terminal takes, or the terminal's currency is not known yet. |
| `TERMINAL_PAYMENT_NO_DEVICE`, `TERMINAL_PAYMENT_MULTIPLE_DEVICES` | 409 | The app cannot take the request. It was created and cancelled, and the same key replays it. Fix the cause, then use a **new** key. |
| `TERMINAL_PAYMENT_DEVICE_OFFLINE` | 409 | The app showed no sign of life for 2 minutes. The request was cancelled. If the terminal was only asleep, wake it and try again at once with a **new** key. Otherwise check that it is on with the app open first. |
| `IDENTITY_UNAVAILABLE` | 503 | The terminal could not be reached on our side. The request was cancelled. Try again with a **new** key. The client does not retry it. |
| `TERMINAL_PAYMENT_NOT_FOUND` | 404 | Read only: no payment with this id under your account, or at another location than your key. |
| `INVALID_CURRENCY` | 400 | The currency is not an ISO 4217 code we know. |
| `IDEMPOTENCY_KEY_REQUIRED`, `IDEMPOTENCY_KEY_REUSED` | 400, 422 | The key was missing or longer than 100 characters, or it was first used for another tid, amount, currency or reference. |

These codes arrive as other errors. `DominaitePermissionException` carries the 403 codes
`TERMINAL_PAYMENTS_NOT_ENABLED` (an Owner or Admin switches terminal payments on in the
location's settings) and `INSUFFICIENT_SCOPE`. A 503 `SERVICE_UNAVAILABLE` is a
`DominaiteTransportException` that the client retries with the same key. A 409 is never retried by
the client. While terminal payments are off for the platform, the create answers a plain
`DominaiteApiException` 404 with no code.

## Webhooks

Webhooks are how you find out a payment succeeded without asking. Point an endpoint at your server
on the dashboard's **Webhooks** tab, pick the events you care about, and store the `whsec_...`
secret it shows you - it is shown exactly once, and regenerating it kills the old one. You can also
register endpoints from your server: see [Webhook endpoints](#webhook-endpoints).

**Verify the signature before you parse the body.** An unverified webhook is an unauthenticated
stranger POSTing JSON at your server.

```csharp
// body must be the RAW request bytes, exactly as received.
if (Webhooks.TryVerify(body, signatureHeader, secret, out var failure))
{
    var evt = JsonDocument.Parse(body);
    // Dedupe on evt.RootElement.GetProperty("id"), enqueue the work, then answer 2xx.
}
else if (failure!.Reason == WebhookFailureReason.TimestampOutOfTolerance)
{
    // A replay, or your clock drifted.
}
```

`Webhooks.Verify` throws `DominaiteWebhookException` instead, if you prefer to catch. Both take
`(payload, signatureHeader, secret, toleranceSeconds, nowUnixSeconds)`; `nowUnixSeconds` is there
for tests and pinned vectors, and null reads the system clock. There is a `byte[]` overload for
handlers that hold the raw request bytes.

`Webhooks.VerifyAndParse` takes the same arguments, verifies first, and only then parses the body
into a typed `WebhookEvent`: `Id`, `Type`, `ApiVersion`, `CreatedAt`, `Data` (the raw `data`
object), plus `Payment` typed for `payment.*` and `verification.*` events, `Agreement` for
`agreement.*` events and `Charge` for `charge.*` events. A body that verifies but is not a readable envelope throws with
`WebhookFailureReason.MalformedPayload`. A readable envelope whose `data` does not map to the
typed model, for example a field of the wrong JSON type, still verifies: `Payment`, `Agreement` or
`Charge` is null and `Data` keeps the data as sent.

```csharp
var evt = Webhooks.VerifyAndParse(body, signatureHeader, secret);
if (evt.Type == WebhookEventTypes.PaymentSucceeded && evt.Payment is { } payment)
{
    await FulfilAsync(payment.OrderReference, payment.TransactionId);
}
```

The MAC comparison is constant-time, and it runs before the timestamp check so an unsigned request
learns nothing about your tolerance window.

The signature arrives in `X-Webhook-Signature` as `t={unix_seconds},v1={lowercase_hex}`: an
HMAC-SHA256 over `"{t}.{raw_body}"` keyed with the UTF-8 bytes of your `whsec_` secret. The default
tolerance is 300 seconds, which matches the server.

Getting the raw body is the part frameworks get wrong. If your handler hands you a deserialized
model and you re-serialize it to verify, property order or whitespace will differ and every
delivery will fail as `SignatureMismatch`. In ASP.NET Core, enable buffering and read the body
before any JSON layer touches it.

### The envelope

Flat JSON, no `success` wrapper - do not branch on a `success` field, there isn't one.

```json
{
  "id": "<delivery id - your dedupe key>",
  "type": "payment.succeeded",
  "apiVersion": "2026-09-25",
  "createdAt": "<ISO 8601 UTC instant of the transition>",
  "data": {
    "transactionId": "...",
    "orderReference": "order-123",
    "orderId": "dom_9a8b7c6d5e4f",
    "pspReference": "...",
    "description": "Pro plan",
    "status": "succeeded",
    "previousStatus": "pending",
    "kind": "sale",
    "amount": 8440,
    "grossAmount": 8701,
    "surchargeAmount": 261,
    "currency": "EUR",
    "paymentMethod": "card",
    "walletType": null,
    "paymentMethodBrand": "visa",
    "paymentMethodLast4": "4242",
    "originalTransactionId": null,
    "idempotencyKey": "order-123"
  }
}
```

Amounts are minor units. On `payment.*` events `amount` is what you are PAID (base), while
`grossAmount` is the card movement; on `payment.refunded` the `amount` is what went back to the
customer. `surchargeAmount`, `previousStatus`, `kind` and `originalTransactionId` are nullable.

`payment.*` data is typed as `PaymentEventData` on `WebhookEvent.Payment`, so each identification
field is a property there. `OrderReference` is your own order reference and the field to match
events to your orders on; refund and cancel events carry the original payment's. `OrderId` is the
hosted checkout order id from the status read, null on refunds, cancellations and payments taken
outside hosted checkout. `PspReference` is the processor's reference, null until the processor has
reported it, so read the status later if a `payment.succeeded` arrives without it. `Description` is
what you sent on create session, null on refund and cancel events. `PaymentMethodBrand` and
`PaymentMethodLast4` are set once a card payment was attempted. `IdempotencyKey` is null on refund
and dispute events. Every identification field except `TransactionId` is nullable and may arrive
as null or be absent; both read as null. Fields this class does not model yet stay on `Raw`.

`apiVersion` is the dated version of the envelope and `data` shapes. New fields are added without
changing it; a new value means a breaking change. Deliveries from servers that predate the field
do not carry it, and `WebhookEvent.ApiVersion` is null for them.

### Events

`payment.succeeded`, `payment.failed`, `payment.requires_capture`, `payment.cancelled`,
`payment.abandoned`, `payment.refunded`, `payment.disputed`, and for stored-card charges and
subscriptions `charge.succeeded`, `charge.retrying`, `charge.failed`, `agreement.activated`,
`agreement.past_due`, `agreement.cancelled`, and for verify-only sessions
`verification.succeeded`, `verification.failed`. Exact case, constants on `WebhookEventTypes`;
registering anything else is rejected.

`payment.succeeded` is the only signal that means money is in hand. `requires_capture` includes
approved pre-auth holds, `cancelled` is a pre-completion void only, `abandoned` is the sweep's
verdict on a checkout that was never paid, and `refunded` fires once per refund from the refund
ledger row rather than from the parent flipping status. `pending` and `processing` are not
webhooked at all - poll session status if you want in-flight UX.

`charge.*` fires for your own one-off charges (`ChargePaymentMethodAsync`). With scheduled charges
on, the platform charges each period of an agreement. It sends a `charge.*` webhook for each of
those charges. `data` is the charge plus the outcome detail, typed as `WebhookEvent.Charge`.
`agreement.*` carries the agreement plus `previousStatus`, typed as `WebhookEvent.Agreement`. Both
carry `data.sequence`.

A verify-only session sends `verification.succeeded` or `verification.failed`, never `payment.*`
events. `data` has the payment shape, typed as `WebhookEvent.Payment`, with `VerifyOnly` true.

On `payment.failed` and `verification.failed`, `DeclineClass` says why the payment failed. It can
be null, for example when nobody declined the payment. The event carries the class known when it
was sent, and the status read carries the current one.

On a payment taken on a terminal that you started with `CreateTerminalPaymentAsync`,
`payment.succeeded` and `payment.failed` carry `data.terminalPayment` (`WebhookEvent.Payment.TerminalPayment`:
`Id`, `TerminalReference` and `Reference`, null when you sent none). It is null on every other
event, so check it before you read it.

### The saved card on payment events

`payment.*` data carries `storedPaymentMethod` (`WebhookEvent.Payment.StoredPaymentMethod`), the
same `StoredPaymentMethod` object as on the status read: id, brand, last four, expiry, status
(`active`, `revoked`, `expired`, `retired`) and `RetiredReason` (`hard_decline`, `chargeback`,
`source_sale_reversed`, or null). It is set on `payment.succeeded` (and `payment.requires_capture`
for an authorization) when the card was stored together with the approval, and null or absent
otherwise.

It can also be null when a card WAS saved: a card can be stored after the approval was already
announced, for example on a server-to-server sale that succeeded synchronously or on a sale the
platform settled later. The status read is the source of truth, so on a `SaveCard` session whose
webhook has no `storedPaymentMethod`, read it with `GetStatusAsync`.

```csharp
if (evt.Payment?.StoredPaymentMethod is { IsChargeable: true } method)
{
    await StoreForCustomerAsync(customerId, method.Id); // pm_...
}
else if (evt.Type == WebhookEventTypes.PaymentSucceeded && sessionAskedToSaveCard)
{
    var status = await client.GetStatusAsync(evt.Payment!.TransactionId);
    // status.StoredPaymentMethod is authoritative
}
```

### Ordering

Deliveries can arrive out of order. Keep the highest sequence you have processed per object and
discard any event whose sequence is not higher; when you need current state, read the object by
id. createdAt can repeat across events, so order by sequence, not createdAt. A sequence of 0 only
comes from events recorded before the counter existed; treat it as older than any positive number.

The object is the agreement (`data.id`) for `agreement.*` and the `chargeId` for a one-off charge.
With scheduled charges on, the object for a charge the platform places on an agreement is the
agreement period (`agreementId` + `periodNumber`). `OrderingKey` on `AgreementEventData` and
`ChargeEventData` gives you that key, and `Sequence` is null on a delivery from a server that
predates the field, which you can treat as 0.

```csharp
var evt = Webhooks.VerifyAndParse(body, signatureHeader, secret);
if (evt.Charge is { } charge)
{
    var sequence = charge.Sequence ?? 0;
    long? last = await store.LastSequenceAsync(charge.OrderingKey); // null when none yet
    if (last is not null && sequence <= last)
    {
        return; // not newer than what you already applied
    }

    await ApplyAsync(charge);
    await store.SaveSequenceAsync(charge.OrderingKey, sequence);
}
```

`payment.*` events carry no sequence; dedupe them on `id` and read status when order matters.

### Delivery

Delivery is **at-least-once**, so the same event can arrive twice and you must dedupe on `id`.
Respond 2xx quickly and queue the work; doing it inline is how you end up timing out and collecting
retries you did not want.

Failed deliveries are retried up to your endpoint's `RetryCount` (default 3, max 10, 0 disables)
spaced 1m / 5m / 30m / 2h / 12h. An endpoint whose initial attempt and every configured retry fail
consecutively is auto-disabled; a later successful delivery re-enables it. Disabling an endpoint
yourself in the dashboard is never overridden. You get at most 25 active endpoints.

### Reconciliation is still mandatory

Webhooks complement your reconciliation sweep, they do not replace it. There are real loss windows -
there is no publish outbox, and chains parked on a disabled endpoint stay parked - so keep a
periodic sweep that reads status for orders you believe are unpaid and settles the difference.

### Webhook endpoints

You can register endpoints from your server too. These calls need a reporting key with the
`webhooks:manage` scope. A payments key never works here: see [Credentials](#credentials). An
endpoint that you add on the dashboard's **Webhooks** tab needs no key.

```csharp
var endpoint = await client.CreateWebhookEndpointAsync(new CreateWebhookEndpointRequest
{
    Url = "https://shop.example.com/webhooks/dominaite",
    Events = [WebhookEventTypes.PaymentSucceeded, WebhookEventTypes.PaymentRefunded],
    IdempotencyKey = "webhook-orders-endpoint",
});
await StoreWebhookSecretAsync(endpoint.Secret!); // whsec_...
```

Store `Secret` at once. Only the first answer has it. After a timeout, retry with the same key.
If the answer has no secret, delete that endpoint and create it again with a new key. Do the same
if you lose the secret later.
`ListWebhookEndpointsAsync` lists your endpoints, and `DeleteWebhookEndpointAsync` removes one.

## Status polling

Use this when you cannot receive webhooks - local development with no public URL, or a network that
will not accept inbound requests - and as the read side of the reconciliation sweep above.

```csharp
var status = await client.GetStatusAsync(session.TransactionId);
if (status.IsPaid) { /* fulfil the order */ }
```

`status.Status` is one of `pending`, `processing`, `succeeded`, `failed`, `refunded`,
`partially_refunded`, `cancelled`, `disputed`, `requires_capture`, `abandoned` - the
`TransactionStatuses` constants, enumerable as `TransactionStatuses.All`. **`succeeded` is the only
value that means the customer paid**, which is what `IsPaid` answers. `IsTerminal` tells you whether
to stop polling, and reports a status it does not recognise as NOT terminal, so a value the API adds
later makes you keep polling instead of closing an open order.

`requires_capture` is **not** "unpaid": the payer has already paid and the funds are held awaiting
capture, which is why `IsPaid` (settled) and `IsTerminal` (finished) both answer false for it. Never
treat it as an abandoned order.

`disputed` is not terminal either: a chargeback is open and resolves later, so keep watching it.
`IsPaid` is false for it too, although the money did move.

`PaymentMethod` says how the payer paid (`PaymentMethodCategories`: `card`, `wallet`,
`bank_transfer`, `sepa`) and `WalletType` which wallet (`WalletTypes`: `apple_pay`, `google_pay`,
`samsung_pay`). Both are null while the payment is open and on older transactions. They are
reporting data, not a money-flow switch: a wallet payment refunds, captures and disputes like a
card. An unknown `WalletType` is a valid wallet the gateway added later, not an error.

Call this from your server, never from the browser, and poll after the payer returns to you or on
your order timeout - not in a tight loop, the endpoint is rate limited per key.

Every response type also carries `Raw` (a `JsonElement`) with the unparsed payload, for fields the
types do not model yet.

## Fields the SDK does not model yet

A new API field never needs a new SDK release:

- Every response type has `Raw`. Read a new response field there.
- Every request type with a body has `Extra`. The SDK adds its entries to the JSON body at the
  top level, and ignores a key that is already a modelled property.
  `ListTransactionsRequest.Extra` adds query parameters the same way.
- Statuses, decline classes and event types are plain strings. A value that the SDK does not
  know is valid, and the SDK never throws on it.

## Errors

Every call throws a subclass of `DominaiteException`. Catch the subclass, and read `Code` for the
machine-readable string where there is one. Every error also carries `RequestId`, the id the API
gave the request, when the API sent one. Quote it to support.

| Exception | When | What to do |
|---|---|---|
| `DominaiteRefusalException` | HTTP 200 with `success: false`. Carries `TransactionId` and `RawResult`. | Branch on `Code`. Do not blind-retry. |
| `DominaiteStorefrontException` | Session create refused because of the storefront: `STOREFRONT_NOT_WHITELISTED` or `STOREFRONT_INACTIVE` (409), `STOREFRONT_MISMATCH` (400, or 200 on a replay). Carries `TransactionId` on a replay and `RawResult`. | Configuration, not a retry. See [Storefront errors](#storefront-errors). |
| `DominaiteAuthException` | 401. `Code` is `INVALID_API_KEY`, `INVALID_SIGNATURE`, `TIMESTAMP_OUT_OF_RANGE`, or `IP_NOT_ALLOWED`. | Fix the key id, secret, server clock, or allowlist. Never retry-loop. |
| `DominaitePermissionException` | 403. The key and the signature were good, but the call is not allowed. `Code` is `INSUFFICIENT_SCOPE` (the key does not have the scope the route needs; the message names it), `VERIFY_ONLY_NOT_ENABLED` or `TERMINAL_PAYMENTS_NOT_ENABLED`. | Use a key that has the scope. For verify-only: we switch it on for your account, so contact Dominaite support. For `TERMINAL_PAYMENTS_NOT_ENABLED`: an Owner or Admin of your account switches terminal payments on in the location's settings. Never retry-loop. |
| `DominaiteRateLimitException` | 429. A limit refused the call and nothing was done. `Code` is `RATE_LIMIT_EXCEEDED`, `CHARGE_VELOCITY_EXCEEDED` or `CHARGE_DECLINE_RATE_EXCEEDED` (`RateLimitErrorCodes`). `RetryAfter` is the wait from the `Retry-After` header, or null when there was none. | Wait `RetryAfter` (a few seconds when null), then retry with the **same** idempotency key. `IsRetryable` is false and the client never retries it. |
| `DominaiteTransportException` | Network failure, timeout, or a 5xx, including one whose body is an HTML error page from a proxy. The charge and the revoke have their own exceptions for the 5xx codes in their own lists; any other 5xx on them is a transport failure. `Code` keeps the gateway's code when the 5xx carried one. | The client already retried it `MaxRetries` times when the call was safe to replay. Retry later with the **same** idempotency key. `IsRetryable` is always true here. |
| `DominaiteChargeException` | `ChargePaymentMethodAsync` got an error code instead of a charge: 404, 409, 422, or a 502 or 503 with a code in `ChargeErrorCodes.All`. Carries `Charge`, `TransactionId` and `RawResult`. | Branch on `Code` (see [Stored payment methods](#stored-payment-methods-recurring)). `CHARGE_OUTCOME_UNKNOWN` carries the `TransactionId` to poll; never retry it under a new key. `IsRetryable` is true for `DUPLICATE_REQUEST` and `PAYMENT_PROCESSING_UNAVAILABLE`. |
| `DominaiteRefundException` | `CreateRefundAsync`, `GetRefundAsync` or `ListRefundsAsync` got an error code instead of a refund: 400, 404, 409 or 422. Carries `RawResult`. | Branch on `Code` (see [Refunds](#refunds)). `IsRetryable` is true for `DUPLICATE_REQUEST` and `REFUND_NOT_FOUND`. |
| `DominaiteTerminalPaymentException` | A terminal payment route got a 4xx with one of `TerminalPaymentErrorCodes`, or the route's own 503 `IDENTITY_UNAVAILABLE`. Carries `RawResult`. | Branch on `Code` (see [Register payments](#register-payments-terminal-payments)). `IsRetryable` is true for `TERMINAL_BUSY`. |
| `DominaiteRevokeException` | `RevokePaymentMethodAsync` was refused: 502 `UPSTREAM_CONTRACT_ERROR` or 503 `MERCHANT_API_UNAVAILABLE`. Nothing changed. | Retry later on 503; contact support on 502. |
| `DominaiteApiException` | Any other rejecting or unexpected response, including a 3xx. `Code` carries the API's reason when it sent one, e.g. `IDEMPOTENCY_KEY_REQUIRED` or `UNSUPPORTED_API_VERSION` on a 400, `PLAN_NOT_FOUND` on a 404. Carries `RawResult`, the whole envelope: the field errors of a 400 are in `error.validationErrors`. | Inspect `HttpStatus` and `Code`. A 404 from `GetStatusAsync` is an unknown transaction id. |
| `DominaiteValidationException` | Bad arguments (non-positive amount, missing field, missing idempotency key, malformed key id, a currency that is not three upper-case letters, an unset transaction window). | Fix the call; nothing was sent. |

Failures of every call that sends an idempotency key also carry `IdempotencyKey`, so a log line
tells you which key to reuse.

The codes have constants per area: `AuthErrorCodes`, `PermissionErrorCodes`,
`RateLimitErrorCodes`, `ErrorCodes` (sessions, idempotency and transient codes),
`ChargeErrorCodes`, `RevokeErrorCodes`, `RefundErrorCodes`, `TerminalPaymentErrorCodes`, `SubscriptionErrorCodes` (plans and
agreements), `WebhookEndpointErrorCodes` and `ValidationErrorCodes` (the field codes of a
`VALIDATION_ERROR`). Branch on those rather than on string literals.

Refusal codes on `DominaiteRefusalException`:

- `PAYMENT_PROCESSING_UNAVAILABLE` - card payments are off right now; nothing was created. Retry
  with the same key (`IsRetryable` is true, and the client retries it for you).
- `DUPLICATE_REQUEST` - an attempt with this idempotency key is still unfinished but its session
  cannot be handed back right now (still being written, or expired and not yet superseded).
  Re-POST the same key shortly, never a fresh one. An open session that CAN be handed back is not
  a refusal: the replay simply returns it.
- `ALREADY_PROCESSED` - this idempotency key's payment already completed.
- `PRIOR_ATTEMPT_FAILED` - the earlier attempt with this key failed; use a fresh key.
- `IDEMPOTENCY_KEY_REUSED` - same key sent with a different body; use a fresh key.

All five arrive as HTTP 200 with `success: false`, not as an HTTP error status. Every code has a
constant on `ErrorCodes` (`ErrorCodes.AlreadyProcessed`, `ErrorCodes.DuplicateRequest`, ...), so
branch on those rather than on string literals.

### Storefront errors

A storefront is one website under your merchant account. When a session is attributed to one,
the gateway can refuse it before anything is created:

- `STOREFRONT_NOT_WHITELISTED` (HTTP 409) - the site's domain is not whitelisted with the payment
  provider yet. Ask Dominaite support to finish the whitelisting; retrying will not help.
- `STOREFRONT_INACTIVE` (HTTP 409) - the storefront was deactivated or deleted.
- `STOREFRONT_MISMATCH` (HTTP 400) - the API key is bound to a different storefront than the one
  the request names. An idempotent replay says the same thing as HTTP 200 with `success: false`.

All three arrive as `DominaiteStorefrontException`, whatever the status, and the client never
retries them:

```csharp
catch (DominaiteStorefrontException error) when (error.Code == ErrorCodes.StorefrontNotWhitelisted)
{
    // Show "payments are not available on this site yet" and alert your ops channel.
}
```

## Refunds

`CreateRefundAsync` refunds a payment, in full or in part: an online payment (a checkout session
or a charge) with a payments key, or a terminal sale with a terminal key. The amount is in minor units of the payment's currency, so convert it with `MinorUnits`
like any other amount. The idempotency key is required and signed, exactly like a charge: derive it
from YOUR refund (the return or credit-note id), and send the same key when you retry. The same key
names the same refund and never refunds twice.

A payments key refunds online (card-not-present) payments. A terminal key refunds only the
terminal sales that its own terminal payments started: pass `Transaction.Id` of the terminal
payment as `transactionId`. Each key gets 404 `PAYMENT_NOT_FOUND` for a payment of the other kind:
a payments key for a terminal sale, a terminal key for an online payment. Until
`GetTerminalPaymentAsync` shows `Transaction`, the refund of a terminal sale answers the same 404.
A key bound to one location refunds only the sales of its location. Anyone who holds a key can
refund up to the paid amount of the payments that key sees, so keep the key on your server.

```csharp
var refund = await client.CreateRefundAsync(transactionId, new RefundRequest
{
    Amount = MinorUnits.From(1500m, "HUF"), // 1500: HUF has 0 decimals on the gateway
    Reason = "Returned item",
    IdempotencyKey = IdempotencyKeys.ForOrder("refund", "rma-77", 1500, "HUF"),
});
// refund.Status is "pending": queued, not done yet.
```

Leave `Amount` null to refund everything still refundable; the SDK then sends no `amount` at all.
Partial refunds add up, and the amount may not exceed what is left after earlier refunds and
refunds still in progress. `Reason` is optional free text, at most 500 characters.

The call answers once the refund is queued (HTTP 202), so the outcome comes later. Read it with
`GetRefundAsync`, or wait for `payment.refunded`:

```csharp
var current = await client.GetRefundAsync(transactionId, refund.RefundId);
if (current.IsTerminal && !current.IsSucceeded)
{
    // current.FailureCode says why; a new attempt needs a new idempotency key.
}
```

`Status` is `pending`, `processing`, `succeeded` or `failed` (constants on `RefundStatuses`); only
`succeeded` and `failed` are final. `Amount` is the amount requested on `pending` (null for
a full refund), the amount being refunded on `processing` (null until a full refund has been
sized), the amount actually refunded on `succeeded`, and always null on `failed`. A failed
refund is a result, not an exception: `FailureCode` is `REFUND_AMOUNT_EXCEEDED`,
`PAYMENT_NOT_REFUNDABLE` or `REFUND_FAILED` (`RefundFailureCodes`); treat any other value as
`REFUND_FAILED`. `failed` is final for that key.

When the money has moved, `payment.refunded` fires once for that refund: `data.transactionId` is
the refund's own transaction id, `data.amount` is that refund's amount, and
`data.originalTransactionId` is the payment you refunded. A failed refund fires no webhook, so poll
`GetRefundAsync` if you need to know about failures.

`ListRefundsAsync` lists the refunds of one payment, newest first, as `GetRefundAsync` reads them.
It also has `RefundedAmount` and `RefundableAmount`. Read `RefundableAmount` before a partial
refund. A refund made in the dashboard counts in `RefundedAmount`, but it is not in the list.

```csharp
var refunds = await client.ListRefundsAsync(transactionId);
if (refunds.RefundableAmount >= 1500) { /* a refund of 1500 can go through */ }
```

A refund call that the gateway refuses throws `DominaiteRefundException`; codes on
`RefundErrorCodes`:

- `PAYMENT_NOT_FOUND` (404) - no payment of the kind your key refunds with this id under your
  account. A payments key sees online payments only. A terminal key sees terminal sales only, and
  only once the terminal payment shows `Transaction`.
- `REFUND_NOT_FOUND` (404, status read only) - right after the create call the refund may not be
  picked up yet. Retryable: poll again for up to 60 seconds.
- `PAYMENT_NOT_REFUNDABLE` (422) - not paid, already fully refunded, or everything left is already
  being refunded. Nothing was queued and the key is not used up.
- `REFUND_AMOUNT_EXCEEDED` (422) - more than what is left to refund; the message names the amount
  left. Nothing was queued and the key is not used up.
- `IDEMPOTENCY_KEY_REUSED` (422) - this key was first used for a different amount, reason or
  payment. Use a fresh key.
- `DUPLICATE_REQUEST` (409) - a request with this key is in progress. Retryable: send the SAME key
  again after a second, for up to 120 seconds.
- `IDEMPOTENCY_KEY_REQUIRED` (400) - the key header was missing or too long.

A 5xx means nothing was queued: it is a `DominaiteTransportException`, retry with the same key.

Captures and voids are issued from the Dominaite dashboard.

## Transactions

`ListTransactionsAsync` lists your online payments in a time window, oldest first, one page at a
time. It needs a reporting key with the `transactions:read` scope. A payments key never works here:
see [Credentials](#credentials). `From` is inclusive, `To` is exclusive, and the window is at most
31 days.

```csharp
var request = new ListTransactionsRequest
{
    From = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
    To = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
};
do
{
    var page = await client.ListTransactionsAsync(request);
    foreach (var item in page.Items)
    {
        await BookAsync(item);
    }

    request.Cursor = page.NextCursor; // null on the last page
}
while (request.Cursor is not null);
```

Each item has the transaction id, your order reference, the type (`payment`, `charge` or
`verification`), the status, the amount, the currency and the refunded amount. The status and the
amount are the same as on the status read. A `verification` item is a card check, not a sale:
leave it out of your revenue.

`Fee`, `NetAmount`, `SettledAt` and `PayoutId` are null until the acquirer settles the payment.
This is usually the next business day. `NetAmount` is the amount minus the fee of this payment
only. Deductions on the whole payout are not in it. `Fee` and `NetAmount` can change after they
appear, so read a settlement day again before you close your books on it.

To get one settlement day, set `SettledFrom` to that day and `SettledTo` to the next day. Keep
`From` and `To` wide enough to cover when those payments were created, for example the last 31
days:

```csharp
var today = DateOnly.FromDateTime(DateTime.UtcNow);
var request = new ListTransactionsRequest
{
    From = DateTimeOffset.UtcNow.AddDays(-31),
    To = DateTimeOffset.UtcNow,
    SettledFrom = today.AddDays(-1),
    SettledTo = today,
};
```

## Integration contract

`GetIntegrationContractAsync` reads the public contract of the API that the client calls. It has
the contract version, the status and event values, and the consent wording versions for
subscription sessions. `Raw` has the whole contract.

## The three identifiers

- `TransactionId` - Dominaite's payment id. Store it, poll status with it.
- `OrderReference` - your own id, echoed back. This is what you search for in your dashboard, so
  put your order or cart id there.
- `OrderId` (`dom_...`) - the provider-facing correlation id. You never need it.

## License

MIT. See [LICENSE](LICENSE).

## Versioning and support

The SDK is 0.x on purpose. A minor release (for example 0.6 to 0.7) can contain a breaking
change. A patch release (0.6.0 to 0.6.1) does not. `CHANGELOG.md` lists every breaking change
and what to do about it. Pin the minor version you tested with, for example
`<PackageReference Include="Dominaite.MerchantSdk" Version="[0.9.0,0.10.0)" />`.

The SDK needs .NET 8 or later. The package targets `net8.0`.

When the API marks your SDK version as deprecated, it sends a `Dominaite-Sdk-Notice` header.
The client turns it into one warning per distinct notice (see
[Logging and warnings](#logging-and-warnings)). The warning names the version to upgrade to and
the sunset date when the notice carries them. Route `OnWarning` to a log you read, so you see
the notice before the sunset date. A response without the header changes nothing.
