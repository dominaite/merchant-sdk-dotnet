using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dominaite.MerchantSdk;

/// <summary>
/// The terminal payment status wire values, as constants plus the enumerable
/// <see cref="TerminalPaymentStatuses.All"/> and <see cref="TerminalPaymentStatuses.Final"/>.
/// </summary>
/// <remarks>
/// These are NOT checkout, charge or refund statuses. Do not read a terminal payment with
/// <see cref="CheckoutStatus.IsPaid"/> or <see cref="CheckoutStatus.IsTerminal"/>, and do not add
/// these values to a list of online statuses: <c>cancelled</c> is in both
/// <see cref="TransactionStatuses"/> and this list, with another meaning. Use
/// <see cref="TerminalPayment.IsFinal"/> or <see cref="Final"/>. Treat a value that is not listed
/// as still open: the API can add statuses later.
/// </remarks>
public static class TerminalPaymentStatuses
{
    /// <summary>Created and waiting for the app on the terminal to take it, at most 90 seconds.</summary>
    public const string Pending = "pending";

    /// <summary>The app took the request and the customer pays on the terminal.</summary>
    public const string Claimed = "claimed";

    /// <summary>The terminal approved the sale. Final.</summary>
    public const string Approved = "approved";

    /// <summary>
    /// The terminal declined the sale. Final. It says what the terminal reported. If
    /// <see cref="TerminalPayment.Transaction"/> shows a charge, the payment record wins.
    /// </summary>
    public const string Declined = "declined";

    /// <summary>
    /// No result 300 seconds after the app took the request, or the terminal could not tell. The
    /// card may be charged. It ends the wait but can still move to <c>approved</c> or
    /// <c>declined</c>: do not charge again by another way, read the payment again later.
    /// </summary>
    public const string Unknown = "unknown";

    /// <summary>
    /// No app took the request, and none can take it now. Final. It says what the platform recorded:
    /// if <see cref="TerminalPayment.Transaction"/> shows a charge, the payment record wins. A new attempt
    /// needs a new idempotency key.
    /// </summary>
    public const string Cancelled = "cancelled";

    /// <summary>
    /// No app took the request within 90 seconds, and no app can take it now. Final. It says what the
    /// platform recorded: if <see cref="TerminalPayment.Transaction"/> shows a charge, the payment
    /// record wins.
    /// </summary>
    public const string Expired = "expired";

    /// <summary>Every status, in the order the contract lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Pending, Claimed, Approved, Declined, Unknown, Cancelled, Expired];

    /// <summary>
    /// The statuses that end the wait, in the order the contract lists them. <c>approved</c>,
    /// <c>declined</c>, <c>cancelled</c> and <c>expired</c> are results of the terminal.
    /// <c>unknown</c> ends the wait too, but the money question stays open.
    /// </summary>
    public static IReadOnlyList<string> Final { get; } = [Approved, Declined, Unknown, Cancelled, Expired];
}

/// <summary>
/// The codes the terminal payment routes answer with, in the order the contract lists them. Not
/// all of them arrive as a <see cref="DominaiteTerminalPaymentException"/>: the two 403 codes
/// (<see cref="InsufficientScope"/> and <see cref="TerminalPaymentsNotEnabled"/>) arrive as a
/// <see cref="DominaitePermissionException"/> like on every route, and
/// <see cref="ServiceUnavailable"/> is a 503 the client retries, so it arrives as a
/// <see cref="DominaiteTransportException"/>. An unlisted code on a 4xx arrives as a
/// <see cref="DominaiteApiException"/> that keeps the code.
/// </summary>
public static class TerminalPaymentErrorCodes
{
    /// <summary>
    /// HTTP 404, create: no terminal of yours with this tid, a decommissioned terminal, or a terminal
    /// at another location than the one your key is bound to. Nothing was created.
    /// </summary>
    public const string TerminalNotFound = "TERMINAL_NOT_FOUND";

    /// <summary>HTTP 409, create: the terminal does not take payments from the Dominaite POS app. Nothing was created.</summary>
    public const string TerminalNotInPosMode = "TERMINAL_NOT_IN_POS_MODE";

    /// <summary>
    /// HTTP 409, create: another request on this terminal is pending or claimed. Nothing was
    /// created. Read your own earlier attempt, or retry with the SAME key once it ended, at most
    /// 390 seconds later. Retryable.
    /// </summary>
    public const string TerminalBusy = "TERMINAL_BUSY";

    /// <summary>
    /// HTTP 422, create: the currency is not the one the terminal takes, or the terminal's currency
    /// is not known yet. Nothing was created.
    /// </summary>
    public const string TerminalPaymentCurrencyMismatch = "TERMINAL_PAYMENT_CURRENCY_MISMATCH";

    /// <summary>
    /// HTTP 403, create: terminal payments are not switched on for the terminal's location. An Owner
    /// or Admin of your account switches them on in the location's settings. Arrives as a
    /// <see cref="DominaitePermissionException"/>.
    /// </summary>
    public const string TerminalPaymentsNotEnabled = "TERMINAL_PAYMENTS_NOT_ENABLED";

    /// <summary>
    /// HTTP 409, create: no Dominaite POS app is activated for this terminal. The request was
    /// cancelled and the same key replays it. Use a new key after you activated the app.
    /// </summary>
    public const string TerminalPaymentNoDevice = "TERMINAL_PAYMENT_NO_DEVICE";

    /// <summary>
    /// HTTP 409, create: more than one Dominaite POS app is activated for this terminal. The request
    /// was cancelled and the same key replays it. Use a new key after only one app is left.
    /// </summary>
    public const string TerminalPaymentMultipleDevices = "TERMINAL_PAYMENT_MULTIPLE_DEVICES";

    /// <summary>
    /// HTTP 409, create: the app on the terminal has shown no sign of life for 2 minutes, so it is
    /// off, asleep or without network. The request was cancelled and the same key replays it. If the
    /// terminal was only asleep, wake it and try again AT ONCE with a NEW key. Otherwise use a new
    /// key after staff checked that the terminal is on with the app open.
    /// </summary>
    public const string TerminalPaymentDeviceOffline = "TERMINAL_PAYMENT_DEVICE_OFFLINE";

    /// <summary>
    /// HTTP 503, create: the terminal could not be reached on our side. The request was cancelled
    /// and no app can take it; the same key replays it. Try again with a new key. The client does
    /// not retry it.
    /// </summary>
    public const string IdentityUnavailable = "IDENTITY_UNAVAILABLE";

    /// <summary>
    /// HTTP 404, read: no request with this id under your account, or a request at another location
    /// than the one your key is bound to.
    /// </summary>
    public const string TerminalPaymentNotFound = "TERMINAL_PAYMENT_NOT_FOUND";

    /// <summary>HTTP 400, create: the currency is not an ISO 4217 code the gateway knows.</summary>
    public const string InvalidCurrency = "INVALID_CURRENCY";

    /// <summary>HTTP 400, create: the Idempotency-Key header is missing or longer than 100 characters.</summary>
    public const string IdempotencyKeyRequired = "IDEMPOTENCY_KEY_REQUIRED";

    /// <summary>HTTP 422, create: this key was first used for another tid, amount, currency or reference.</summary>
    public const string IdempotencyKeyReused = "IDEMPOTENCY_KEY_REUSED";

    /// <summary>
    /// HTTP 403: the key does not hold the <c>terminal-payments</c> scope. Arrives as a
    /// <see cref="DominaitePermissionException"/>.
    /// </summary>
    public const string InsufficientScope = "INSUFFICIENT_SCOPE";

    /// <summary>
    /// HTTP 503, create: nothing was created. The client retries it with the same key and
    /// body, and it arrives as a <see cref="DominaiteTransportException"/> when every attempt fails.
    /// </summary>
    public const string ServiceUnavailable = "SERVICE_UNAVAILABLE";

    /// <summary>Every code above, in the order the contract lists them.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        TerminalNotFound,
        TerminalNotInPosMode,
        TerminalBusy,
        TerminalPaymentCurrencyMismatch,
        TerminalPaymentsNotEnabled,
        TerminalPaymentNoDevice,
        TerminalPaymentMultipleDevices,
        TerminalPaymentDeviceOffline,
        IdentityUnavailable,
        TerminalPaymentNotFound,
        InvalidCurrency,
        IdempotencyKeyRequired,
        IdempotencyKeyReused,
        InsufficientScope,
        ServiceUnavailable,
    ];
}

/// <summary>
/// A terminal payment route answered with one of the <see cref="TerminalPaymentErrorCodes"/>
/// instead of a payment: HTTP 400, 404, 409 or 422 on a 4xx, and the 503
/// <c>IDENTITY_UNAVAILABLE</c>. Branch on <see cref="DominaiteException.Code"/>.
/// </summary>
/// <remarks>
/// <see cref="DominaiteException.IsRetryable"/> is true for <c>TERMINAL_BUSY</c> only: another
/// request is on this terminal. Read your own earlier attempt, or retry with the SAME key once it
/// ended, for at most 390 seconds. <c>TERMINAL_NOT_FOUND</c>, <c>TERMINAL_NOT_IN_POS_MODE</c>,
/// <c>TERMINAL_PAYMENT_CURRENCY_MISMATCH</c> and <c>INVALID_CURRENCY</c> mean fix the request:
/// nothing was created. <c>TERMINAL_PAYMENT_NO_DEVICE</c>, <c>TERMINAL_PAYMENT_MULTIPLE_DEVICES</c>,
/// <c>TERMINAL_PAYMENT_DEVICE_OFFLINE</c> and <c>IDENTITY_UNAVAILABLE</c> mean the request was
/// created and at once cancelled: the same key answers that cancelled request, so fix the cause
/// and use a NEW key. For <c>TERMINAL_PAYMENT_DEVICE_OFFLINE</c> and <c>IDENTITY_UNAVAILABLE</c> the
/// cause may be gone within seconds, so try again with a new key at once. <c>IDEMPOTENCY_KEY_REUSED</c> means the key was first used for another
/// request. Credentials failures stay <see cref="DominaiteAuthException"/>, the 403 codes stay
/// <see cref="DominaitePermissionException"/>, and a 404 with no code (terminal payments are off
/// for the platform) is a <see cref="DominaiteApiException"/>.
/// </remarks>
public sealed class DominaiteTerminalPaymentException : DominaiteException
{
    /// <summary>Initializes a new instance of the <see cref="DominaiteTerminalPaymentException"/> class.</summary>
    /// <param name="httpStatus">The HTTP status code.</param>
    /// <param name="code">The machine-readable reason. See <see cref="TerminalPaymentErrorCodes"/>.</param>
    /// <param name="message">The human-readable reason from the API.</param>
    /// <param name="rawResult">The whole envelope, as received.</param>
    public DominaiteTerminalPaymentException(int httpStatus, string code, string message, JsonElement rawResult)
        : base(message)
    {
        this.HttpStatus = httpStatus;
        this.Code = code;
        this.RawResult = rawResult;
    }

    /// <summary>The whole envelope exactly as received, for fields the typed surface does not model.</summary>
    public JsonElement RawResult { get; }

    /// <inheritdoc />
    public override bool IsRetryable
        => string.Equals(this.Code, TerminalPaymentErrorCodes.TerminalBusy, StringComparison.Ordinal);
}

/// <summary>
/// The parameters for <see cref="DominaiteClient.CreateTerminalPaymentAsync"/>.
/// </summary>
/// <remarks>
/// Property order here is the JSON order on the wire, and the body is serialized exactly once: the
/// bytes that are hashed for the signature are the bytes that are sent. Null members are omitted.
/// </remarks>
public sealed class TerminalPaymentRequest
{
    /// <summary>The terminal's TID, as you see it on the terminal. Required, at most 50 characters.</summary>
    public string? Tid { get; set; }

    /// <summary>
    /// The amount in MINOR units of the currency exponent the gateway uses: 10100 is 101.00 EUR,
    /// and 1500 is 1,500 HUF (see <see cref="MinorUnits"/>). Above 0.
    /// </summary>
    public long Amount { get; set; }

    /// <summary>ISO 4217 code in upper case. It must be the currency the terminal takes.</summary>
    public string? Currency { get; set; }

    /// <summary>Your own reference for the sale, at most 64 characters. Echoed on reads and webhooks.</summary>
    public string? Reference { get; set; }

    /// <summary>
    /// The idempotency key. Required, and signed: it travels in the header and in the signature,
    /// never in the body.
    /// </summary>
    /// <remarks>
    /// Derive it from YOUR sale (the receipt or basket id) and its attempt number, for example
    /// with <see cref="IdempotencyKeys.ForOrder"/> and scope "terminal", never at random per call.
    /// A retry of the same attempt (network error, 5xx) sends the same key. A new attempt uses the
    /// next number. The exceptions are <c>IDENTITY_UNAVAILABLE</c> (503) and
    /// <c>TERMINAL_PAYMENT_DEVICE_OFFLINE</c>: the request was cancelled, so the next call needs a
    /// new key, the next attempt number. The same key with the same body answers the same payment
    /// and never starts a second one. A new key always starts a new payment. Null or blank is rejected before anything is sent.
    /// </remarks>
    [JsonIgnore]
    public string? IdempotencyKey { get; set; }

    /// <summary>
    /// Extra body fields this class does not model yet. Merged into the JSON body at the top
    /// level; a key that collides with a modelled property is ignored.
    /// </summary>
    [JsonIgnore]
    public IDictionary<string, object?> Extra { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);
}

/// <summary>
/// What the terminal reported about the sale, on <see cref="TerminalPayment.Result"/>. Each member
/// is null when the terminal did not send it.
/// </summary>
public sealed class TerminalPaymentResult
{
    /// <summary>The terminal's result code of the sale.</summary>
    public string? ResultCode { get; set; }

    /// <summary>The authorization code of an approved sale.</summary>
    public string? AuthorizationCode { get; set; }

    /// <summary>The card number, masked. Never the full number.</summary>
    public string? MaskedPan { get; set; }

    /// <summary>The card scheme, for example VISA or MASTERCARD.</summary>
    public string? CardScheme { get; set; }

    /// <summary>The terminal's own id of the sale.</summary>
    public string? TerminalTransactionId { get; set; }

    /// <summary>The terminal's message, for your staff. Do not branch on it.</summary>
    public string? Message { get; set; }
}

/// <summary>
/// The payment record linked to a terminal payment, on <see cref="TerminalPayment.Transaction"/>.
/// Only a read carries it.
/// </summary>
public sealed class TerminalPaymentTransaction
{
    /// <summary>
    /// The payment record's id: the <c>data.transactionId</c> of this sale's <c>payment.*</c>
    /// webhooks, and the id a terminal key passes to <see cref="DominaiteClient.CreateRefundAsync"/>.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// The payment record's own status now, such as <c>succeeded</c> or <c>failed</c>: one of the
    /// <see cref="TransactionStatuses"/> values, NOT a <see cref="TerminalPaymentStatuses"/> value.
    /// Where it shows a charge, it wins over <see cref="TerminalPayment.Status"/>.
    /// </summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>When the request was linked to the payment record (UTC).</summary>
    public DateTimeOffset? LinkedAt { get; set; }
}

/// <summary>
/// A card payment that your register started on one of your terminals. What
/// <see cref="DominaiteClient.CreateTerminalPaymentAsync"/>,
/// <see cref="DominaiteClient.GetTerminalPaymentAsync"/> and
/// <see cref="DominaiteClient.WaitForTerminalPaymentAsync"/> return.
/// </summary>
/// <remarks>
/// The gateway leaves out a field that has no value, and the SDK reads absent as null.
/// </remarks>
public sealed class TerminalPayment
{
    /// <summary>The id to read the payment with.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// One of the <see cref="TerminalPaymentStatuses"/> values, or a value added later. Ask
    /// <see cref="IsFinal"/>: do not use <see cref="CheckoutStatus.IsPaid"/> or
    /// <see cref="CheckoutStatus.IsTerminal"/> for a terminal payment.
    /// </summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The tid you sent.</summary>
    public string Tid { get; set; } = string.Empty;

    /// <summary>The amount you sent, in MINOR units.</summary>
    public long Amount { get; set; }

    /// <summary>The currency you sent.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>The reference you sent. Null when you sent none.</summary>
    public string? Reference { get; set; }

    /// <summary>TP and 16 characters: the invoice number the terminal uses for the sale.</summary>
    public string TerminalReference { get; set; } = string.Empty;

    /// <summary>When the request was created (UTC).</summary>
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>
    /// <see cref="CreatedAt"/> plus 90 seconds (UTC): a request no app has taken by then is
    /// expired.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>When the app on the terminal took the request (UTC). Null before that.</summary>
    public DateTimeOffset? ClaimedAt { get; set; }

    /// <summary>When the payment reached its current final status (UTC). Null while it is pending or claimed.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// What the terminal reported. Set on <c>approved</c>, <c>declined</c> and <c>unknown</c> only,
    /// and an empty object on an <c>unknown</c> that the terminal never reported.
    /// </summary>
    public TerminalPaymentResult? Result { get; set; }

    /// <summary>
    /// A read only: the create and its replay leave it out. The payment record of this sale. Null
    /// until the request is linked to it, and the link can come later than the status, so read the
    /// payment again. Look at it before you act on <c>declined</c>, <c>expired</c> or
    /// <c>cancelled</c>: a payment record that shows a charge wins.
    /// </summary>
    public TerminalPaymentTransaction? Transaction { get; set; }

    /// <summary>
    /// Set on <c>cancelled</c> only: the code the create answered, such as
    /// <c>TERMINAL_PAYMENT_NO_DEVICE</c>, <c>TERMINAL_PAYMENT_MULTIPLE_DEVICES</c>,
    /// <c>TERMINAL_PAYMENT_DEVICE_OFFLINE</c> or <c>IDENTITY_UNAVAILABLE</c>. Null when the gateway
    /// sent none. Read it as text: a code added later is passed on as it came.
    /// </summary>
    public string? CancelReason { get; set; }

    /// <summary>The unwrapped payment object as the gateway sent it, for fields this class does not model yet.</summary>
    [JsonIgnore]
    public JsonElement Raw { get; set; }

    /// <summary>
    /// The id the API gave this request: the <c>Dominaite-Request-Id</c> header, else the body's
    /// <c>metadata.requestId</c>. Null when the API sent no id. Quote it to Dominaite support.
    /// </summary>
    [JsonIgnore]
    public string? RequestId { get; internal set; }

    /// <summary>
    /// True when <see cref="Status"/> is one of <see cref="TerminalPaymentStatuses.Final"/>.
    /// <c>unknown</c> is final for the wait, but the money question stays open. A status this SDK
    /// does not recognise is NOT final.
    /// </summary>
    [JsonIgnore]
    public bool IsFinal => TerminalPaymentStatuses.Final.Contains(this.Status, StringComparer.Ordinal);
}
