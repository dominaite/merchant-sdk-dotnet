using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Dominaite.MerchantSdk.Tests;

/// <summary>
/// <see cref="Webhooks.VerifyAndParse(string, string, string, int, long?)"/>: the envelope
/// (<c>apiVersion</c>, <c>createdAt</c>), the typed <c>payment.*</c> and <c>verification.*</c>
/// data with its <c>storedPaymentMethod</c>, the typed <c>agreement.*</c> and <c>charge.*</c> data
/// with their <c>sequence</c>, and payloads from servers that predate those fields.
/// </summary>
public class WebhookEventTests
{
    private const string Secret = "whsec_abababababababababababababababababababababababababababababababab";

    private const long Timestamp = 1758800000;

    // The canonical cross-SDK vector from WebhookTests, byte-identical. It predates apiVersion.
    private const string CanonicalBody = """{"id":"7f9c24e5-1d1f-4c0a-9b6c-2f3a4d5e6f70","type":"payment.succeeded","createdAt":"2026-08-20T14:00:00Z","data":{"transactionId":"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0","status":"succeeded","previousStatus":"pending","kind":"sale","amount":8440,"grossAmount":8701,"surchargeAmount":261,"currency":"EUR","originalTransactionId":null,"idempotencyKey":"order-123"}}""";

    private const string CanonicalHeader = "t=1755700000,v1=5305bcf1302fdaba8f8c19a20c899e916fb4d2a7d8d547c62529ff87c4697b72";

    private const string PaymentBody = """{"id":"7f9c24e5-1d1f-4c0a-9b6c-2f3a4d5e6f70","type":"payment.succeeded","apiVersion":"2026-09-25","createdAt":"2026-09-25T10:00:00Z","data":{"transactionId":"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0","status":"succeeded","amount":8440,"currency":"EUR"}}""";

    // A saveCard payment as the gateway serializes it: nulls present, the stored card alongside.
    private const string SavedCardPaymentBody = """{"id":"7f9c24e5-1d1f-4c0a-9b6c-2f3a4d5e6f71","type":"payment.succeeded","apiVersion":"2026-09-25","createdAt":"2026-09-25T10:00:00Z","data":{"transactionId":"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0","status":"succeeded","previousStatus":"pending","kind":"sale","amount":2500,"grossAmount":2500,"surchargeAmount":null,"currency":"EUR","paymentMethod":"card","walletType":null,"originalTransactionId":null,"idempotencyKey":"checkout-order-1042-2500-EUR","orderReference":"order-1042","orderId":"dom_9a8b7c6d5e4f","description":null,"paymentMethodBrand":"visa","paymentMethodLast4":"4242","storedPaymentMethod":{"id":"pm_0123456789abcdef0123456789abcdef","brand":"visa","last4":"4242","expiryMonth":12,"expiryYear":2030,"status":"active","retiredReason":null}}}""";

    private const string RefundedBody = """{"id":"7f9c24e5-1d1f-4c0a-9b6c-2f3a4d5e6f72","type":"payment.refunded","apiVersion":"2026-09-25","createdAt":"2026-09-26T10:05:40Z","data":{"transactionId":"5b6c7d8e-9f0a-4b1c-8d2e-3f4a5b6c7d8e","status":"succeeded","previousStatus":null,"kind":"refund","amount":1000,"grossAmount":1000,"surchargeAmount":null,"currency":"EUR","paymentMethod":"card","walletType":null,"originalTransactionId":"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0","idempotencyKey":null,"orderReference":"order-1042","orderId":null,"description":null,"paymentMethodBrand":"visa","paymentMethodLast4":"4242","storedPaymentMethod":null}}""";

    private const string AgreementBody = """{"id":"a1b2c3d4-0000-4000-8000-000000000001","type":"agreement.past_due","apiVersion":"2026-09-25","createdAt":"2026-09-25T10:00:00.1234567Z","data":{"id":"agr_0123456789abcdef0123456789abcdef","planId":"plan_0123456789abcdef0123456789abcdef","customerReference":"cust-42","storedPaymentMethodId":"pm_0123456789abcdef0123456789abcdef","status":"past_due","previousStatus":"active","amount":2500,"currency":"EUR","intervalUnit":"month","intervalCount":1,"periodCount":null,"trialDays":0,"nextChargeAt":"2026-10-01T00:00:00Z","activatedAt":"2026-09-01T00:00:00Z","cancelledAt":null,"version":1,"sequence":3}}""";

    private const string PlatformChargeBody = """{"id":"a1b2c3d4-0000-4000-8000-000000000002","type":"charge.retrying","apiVersion":"2026-09-25","createdAt":"2026-09-25T10:00:00Z","data":{"chargeId":"ch_33333333333343338333333333333333","transactionId":"33333333-3333-4333-8333-333333333333","storedPaymentMethodId":"pm_0123456789abcdef0123456789abcdef","agreementId":"agr_0123456789abcdef0123456789abcdef","customerReference":"cust-42","outcome":"retrying","periodNumber":2,"attemptNumber":1,"amount":2500,"currency":"EUR","paymentMethod":{"brand":"visa","last4":"4242"},"orderReference":"sub-42-2","description":null,"declineClass":"soft_funds","declineCode":"51","nextAttemptAt":"2026-09-26T10:00:00Z","nextChargeAt":null,"sequence":5}}""";

    private const string OneOffChargeBody = """{"id":"a1b2c3d4-0000-4000-8000-000000000003","type":"charge.succeeded","apiVersion":"2026-09-25","createdAt":"2026-09-25T10:00:00Z","data":{"chargeId":"ch_44444444444444448444444444444444","transactionId":"44444444-4444-4444-8444-444444444444","storedPaymentMethodId":"pm_0123456789abcdef0123456789abcdef","agreementId":null,"customerReference":null,"outcome":"succeeded","periodNumber":null,"attemptNumber":null,"amount":990,"currency":"EUR","paymentMethod":{"brand":"visa","last4":"4242"},"orderReference":"order-1043","description":null,"declineClass":null,"declineCode":null,"nextAttemptAt":null,"nextChargeAt":null,"sequence":1}}""";

    // Shaped as a server before apiVersion and sequence: same events, neither field.
    private const string OldAgreementBody = """{"id":"a1b2c3d4-0000-4000-8000-000000000004","type":"agreement.activated","createdAt":"2026-09-20T10:00:00Z","data":{"id":"agr_0123456789abcdef0123456789abcdef","planId":"plan_0123456789abcdef0123456789abcdef","customerReference":"cust-42","storedPaymentMethodId":null,"status":"active","previousStatus":"pending","amount":2500,"currency":"EUR","intervalUnit":"month","intervalCount":1,"periodCount":12,"trialDays":0,"nextChargeAt":"2026-10-20T10:00:00Z","activatedAt":"2026-09-20T10:00:00Z","cancelledAt":null,"version":1}}""";

    private const string OldChargeBody = """{"id":"a1b2c3d4-0000-4000-8000-000000000005","type":"charge.failed","createdAt":"2026-09-20T10:00:00Z","data":{"chargeId":"ch_44444444444444448444444444444444","transactionId":"44444444-4444-4444-8444-444444444444","storedPaymentMethodId":"pm_0123456789abcdef0123456789abcdef","agreementId":null,"customerReference":null,"outcome":"failed","periodNumber":null,"attemptNumber":null,"amount":990,"currency":"EUR","paymentMethod":{"brand":"visa","last4":"4242"},"orderReference":"order-1043","description":null,"declineClass":"hard","declineCode":"05","nextAttemptAt":null,"nextChargeAt":null}}""";

    // A verify-only session's events as the gateway serializes them: the payment data shape, with
    // verifyOnly true. The failed one carries the decline class.
    private const string VerificationSucceededBody = """{"id":"b1b2c3d4-0000-4000-8000-000000000001","type":"verification.succeeded","apiVersion":"2026-09-25","createdAt":"2026-10-01T09:00:00Z","data":{"transactionId":"55555555-5555-4555-8555-555555555555","status":"requires_capture","previousStatus":"pending","amount":100,"grossAmount":100,"surchargeAmount":null,"currency":"EUR","paymentMethod":"card","walletType":null,"originalTransactionId":null,"idempotencyKey":"verify-cust-42","orderReference":null,"orderId":"dom_1a2b3c4d5e6f","pspReference":null,"description":null,"paymentMethodBrand":"visa","paymentMethodLast4":"4242","storedPaymentMethod":{"id":"pm_0123456789abcdef0123456789abcdef","brand":"visa","last4":"4242","expiryMonth":12,"expiryYear":2030,"status":"active","retiredReason":null},"verifyOnly":true,"declineClass":null}}""";

    private const string VerificationFailedBody = """{"id":"b1b2c3d4-0000-4000-8000-000000000002","type":"verification.failed","apiVersion":"2026-09-25","createdAt":"2026-10-01T09:00:00Z","data":{"transactionId":"55555555-5555-4555-8555-555555555555","status":"failed","previousStatus":"pending","amount":100,"grossAmount":100,"surchargeAmount":null,"currency":"EUR","paymentMethod":"card","walletType":null,"originalTransactionId":null,"idempotencyKey":"verify-cust-42","orderReference":null,"orderId":"dom_1a2b3c4d5e6f","pspReference":null,"description":null,"paymentMethodBrand":"visa","paymentMethodLast4":"0002","storedPaymentMethod":null,"verifyOnly":true,"declineClass":"hard"}}""";

    // A declined payment's event: payment.failed carries the decline class too.
    private const string PaymentFailedBody = """{"id":"7f9c24e5-1d1f-4c0a-9b6c-2f3a4d5e6f73","type":"payment.failed","apiVersion":"2026-09-25","createdAt":"2026-10-11T10:00:00Z","data":{"transactionId":"0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0","status":"failed","previousStatus":"pending","amount":2500,"currency":"EUR","verifyOnly":false,"declineClass":"soft_funds"}}""";

    private static string Sign(string body, long timestamp = Timestamp)
    {
        var mac = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(Secret),
            Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body));
        return $"t={timestamp},v1={Convert.ToHexString(mac).ToLowerInvariant()}";
    }

    private static WebhookEvent Parse(string body)
        => Webhooks.VerifyAndParse(body, Sign(body), Secret, Webhooks.DefaultToleranceSeconds, Timestamp);

    [Fact]
    public void ATerminalSalesPaymentEventCarriesTheTerminalPayment_AndParsesWithoutIt()
    {
        var terminalPayment = """{"id":"3f2b8c1e-9a4d-4e6f-8b7a-1c2d3e4f5a6b","reference":"receipt-1042","terminalReference":"TP0123456789ABCDEF"}""";
        var body = PaymentBody.Replace("\"currency\":\"EUR\"}}", $"\"currency\":\"EUR\",\"terminalPayment\":{terminalPayment}}}}}", StringComparison.Ordinal);

        var sale = Parse(body).Payment!.TerminalPayment!;

        Assert.Equal("3f2b8c1e-9a4d-4e6f-8b7a-1c2d3e4f5a6b", sale.Id);
        Assert.Equal("receipt-1042", sale.Reference);
        Assert.Equal("TP0123456789ABCDEF", sale.TerminalReference);
        Assert.Null(Parse(PaymentBody).Payment!.TerminalPayment);

        // A value of the wrong shape never fails a signed event.
        var odd = PaymentBody.Replace("\"currency\":\"EUR\"}}", "\"currency\":\"EUR\",\"terminalPayment\":7}}", StringComparison.Ordinal);
        Assert.Null(Parse(odd).Payment!.TerminalPayment);
    }

    [Fact]
    public void TheEnvelopeCarriesApiVersionAndCreatedAt()
    {
        var evt = Parse(PaymentBody);

        Assert.Equal("7f9c24e5-1d1f-4c0a-9b6c-2f3a4d5e6f70", evt.Id);
        Assert.Equal(WebhookEventTypes.PaymentSucceeded, evt.Type);
        Assert.Equal("2026-09-25", evt.ApiVersion);
        Assert.Equal(new DateTimeOffset(2026, 9, 25, 10, 0, 0, TimeSpan.Zero), evt.CreatedAt);
        Assert.Equal(8440, evt.Data.GetProperty("amount").GetInt64());
        Assert.Null(evt.Agreement);
        Assert.Null(evt.Charge);
    }

    [Fact]
    public void APaymentEventIsTyped()
    {
        var evt = Parse(PaymentBody);

        var payment = Assert.IsType<PaymentEventData>(evt.Payment);
        Assert.Equal("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0", payment.TransactionId);
        Assert.Equal(TransactionStatuses.Succeeded, payment.Status);
        Assert.Equal(8440, payment.Amount);
        Assert.Equal("EUR", payment.Currency);
        Assert.Equal(8440, payment.Raw.GetProperty("amount").GetInt64());

        // A payment without a saved card: the field is simply absent.
        Assert.Null(payment.StoredPaymentMethod);
        Assert.Null(Parse(AgreementBody).Payment);
        Assert.Null(Parse(OneOffChargeBody).Payment);
    }

    [Fact]
    public void TheCanonicalVectorReadsItsAmountsTyped()
    {
        var payment = Webhooks.VerifyAndParse(
            CanonicalBody, CanonicalHeader, Secret, Webhooks.DefaultToleranceSeconds, 1755700000 + 10).Payment!;

        Assert.Equal(8440, payment.Amount);
        Assert.Equal(8701, payment.GrossAmount);
        Assert.Equal(261, payment.SurchargeAmount);
        Assert.Equal("pending", payment.PreviousStatus);
        Assert.Equal("sale", payment.Kind);
        Assert.Null(payment.OriginalTransactionId);
        Assert.Equal("order-123", payment.IdempotencyKey);
        Assert.Null(payment.StoredPaymentMethod);
    }

    [Fact]
    public void APaymentThatSavedACardCarriesTheStoredPaymentMethod()
    {
        var payment = Parse(SavedCardPaymentBody).Payment!;

        Assert.Equal("order-1042", payment.OrderReference);
        Assert.Equal("dom_9a8b7c6d5e4f", payment.OrderId);
        Assert.Equal("card", payment.PaymentMethod);
        Assert.Equal("visa", payment.PaymentMethodBrand);
        Assert.Equal("4242", payment.PaymentMethodLast4);
        Assert.Null(payment.SurchargeAmount);
        Assert.Null(payment.Description);

        var method = Assert.IsType<StoredPaymentMethod>(payment.StoredPaymentMethod);
        Assert.Equal("pm_0123456789abcdef0123456789abcdef", method.Id);
        Assert.Equal("visa", method.Brand);
        Assert.Equal("4242", method.Last4);
        Assert.Equal(12, method.ExpiryMonth);
        Assert.Equal(2030, method.ExpiryYear);
        Assert.Equal(StoredPaymentMethodStatuses.Active, method.Status);
        Assert.Null(method.RetiredReason);
        Assert.True(method.IsChargeable);
    }

    [Fact]
    public void AnExplicitNullStoredPaymentMethodReadsAsNull()
    {
        var body = SavedCardPaymentBody[..SavedCardPaymentBody.IndexOf("\"storedPaymentMethod\"", StringComparison.Ordinal)]
            + "\"storedPaymentMethod\":null}}";

        var payment = Parse(body).Payment!;

        Assert.Null(payment.StoredPaymentMethod);
        Assert.Equal("order-1042", payment.OrderReference);
    }

    [Fact]
    public void ARetiredStoredPaymentMethodCarriesItsReason()
    {
        var body = SavedCardPaymentBody.Replace(
            "\"status\":\"active\",\"retiredReason\":null",
            "\"status\":\"retired\",\"retiredReason\":\"hard_decline\"",
            StringComparison.Ordinal);
        Assert.NotEqual(SavedCardPaymentBody, body);

        var method = Parse(body).Payment!.StoredPaymentMethod!;

        Assert.Equal(StoredPaymentMethodStatuses.Retired, method.Status);
        Assert.Equal(StoredPaymentMethodRetiredReasons.HardDecline, method.RetiredReason);
        Assert.False(method.IsChargeable);
    }

    [Fact]
    public void APaymentRefundedEventNamesTheRefundedPayment()
    {
        var evt = Parse(RefundedBody);

        Assert.Equal(WebhookEventTypes.PaymentRefunded, evt.Type);
        var payment = evt.Payment!;
        Assert.Equal("5b6c7d8e-9f0a-4b1c-8d2e-3f4a5b6c7d8e", payment.TransactionId);
        Assert.Equal("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0", payment.OriginalTransactionId);
        Assert.Equal(1000, payment.Amount);
        Assert.Null(payment.StoredPaymentMethod);
    }

    [Fact]
    public void AVerificationSucceededEventIsTypedWithTheSavedCard()
    {
        var evt = Parse(VerificationSucceededBody);

        Assert.Equal(WebhookEventTypes.VerificationSucceeded, evt.Type);
        Assert.Null(evt.Agreement);
        Assert.Null(evt.Charge);
        var payment = Assert.IsType<PaymentEventData>(evt.Payment);
        Assert.True(payment.VerifyOnly);
        Assert.Null(payment.DeclineClass);
        Assert.Equal(TransactionStatuses.RequiresCapture, payment.Status);
        Assert.Equal(100, payment.Amount);
        Assert.Equal("verify-cust-42", payment.IdempotencyKey);
        Assert.Equal("pm_0123456789abcdef0123456789abcdef", payment.StoredPaymentMethod!.Id);
        Assert.True(payment.Raw.GetProperty("verifyOnly").GetBoolean());
    }

    [Fact]
    public void AVerificationFailedEventCarriesTheDeclineClass()
    {
        var evt = Parse(VerificationFailedBody);

        Assert.Equal(WebhookEventTypes.VerificationFailed, evt.Type);
        var payment = evt.Payment!;
        Assert.True(payment.VerifyOnly);
        Assert.Equal(DeclineClasses.Hard, payment.DeclineClass);
        Assert.Equal(TransactionStatuses.Failed, payment.Status);
        Assert.Null(payment.StoredPaymentMethod);
    }

    [Fact]
    public void APaymentFailedEventCarriesTheDeclineClass()
    {
        var evt = Parse(PaymentFailedBody);

        Assert.Equal(WebhookEventTypes.PaymentFailed, evt.Type);
        var payment = evt.Payment!;
        Assert.False(payment.VerifyOnly);
        Assert.Equal(DeclineClasses.SoftFunds, payment.DeclineClass);
        Assert.Equal(TransactionStatuses.Failed, payment.Status);
    }

    /// <summary>
    /// A payment event carries <c>verifyOnly</c> false, and <c>declineClass</c> null when nobody
    /// declined the payment; an older server sends neither field. Both read the same.
    /// </summary>
    [Fact]
    public void APaymentEventIsNotVerifyOnly_WithOrWithoutTheFields()
    {
        var withFields = SavedCardPaymentBody[..^2] + ",\"verifyOnly\":false,\"declineClass\":null}}";

        foreach (var payment in new[] { Parse(withFields).Payment!, Parse(PaymentBody).Payment! })
        {
            Assert.False(payment.VerifyOnly);
            Assert.Null(payment.DeclineClass);
        }
    }

    [Fact]
    public void TheCanonicalVectorParses_WithoutApiVersion()
    {
        var evt = Webhooks.VerifyAndParse(
            CanonicalBody, CanonicalHeader, Secret, Webhooks.DefaultToleranceSeconds, 1755700000 + 10);

        Assert.Equal(WebhookEventTypes.PaymentSucceeded, evt.Type);
        Assert.Null(evt.ApiVersion);
        Assert.Equal(new DateTimeOffset(2026, 8, 20, 14, 0, 0, TimeSpan.Zero), evt.CreatedAt);
        Assert.Equal("order-123", evt.Data.GetProperty("idempotencyKey").GetString());
    }

    [Fact]
    public void AnAgreementEventCarriesSequenceAndCreatedAt()
    {
        var evt = Parse(AgreementBody);

        Assert.Null(evt.Charge);
        var agreement = Assert.IsType<AgreementEventData>(evt.Agreement);
        Assert.Equal(3, agreement.Sequence);
        Assert.Equal("agr_0123456789abcdef0123456789abcdef", agreement.OrderingKey);
        Assert.Equal("past_due", agreement.Status);
        Assert.Equal("active", agreement.PreviousStatus);
        Assert.Equal(2500, agreement.Amount);
        Assert.Null(agreement.PeriodCount);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), agreement.NextChargeAt);
        Assert.Equal(DateTimeOffset.Parse("2026-09-25T10:00:00.1234567Z", CultureInfo.InvariantCulture), evt.CreatedAt);
        Assert.Equal("2026-09-25", evt.ApiVersion);
    }

    [Fact]
    public void APlatformChargeEventIsOrderedPerAgreementPeriod()
    {
        var evt = Parse(PlatformChargeBody);

        Assert.Null(evt.Agreement);
        var charge = Assert.IsType<ChargeEventData>(evt.Charge);
        Assert.Equal(5, charge.Sequence);
        Assert.Equal("agr_0123456789abcdef0123456789abcdef/2", charge.OrderingKey);
        Assert.Equal("retrying", charge.Outcome);
        Assert.Equal(DeclineClasses.SoftFunds, charge.DeclineClass);
        Assert.Equal(new DateTimeOffset(2026, 9, 26, 10, 0, 0, TimeSpan.Zero), charge.NextAttemptAt);
        Assert.Equal("4242", charge.Raw.GetProperty("paymentMethod").GetProperty("last4").GetString());
        Assert.Equal(new DateTimeOffset(2026, 9, 25, 10, 0, 0, TimeSpan.Zero), evt.CreatedAt);
    }

    [Fact]
    public void AOneOffChargeEventIsOrderedPerChargeId()
    {
        var charge = Parse(OneOffChargeBody).Charge!;

        Assert.Equal(1, charge.Sequence);
        Assert.Null(charge.AgreementId);
        Assert.Equal("ch_44444444444444448444444444444444", charge.OrderingKey);
    }

    [Fact]
    public void AChargeEventCarriesItsCardBrandAndLast4Typed()
    {
        var method = Assert.IsType<ChargeEventPaymentMethod>(Parse(PlatformChargeBody).Charge!.PaymentMethod);

        Assert.Equal("visa", method.Brand);
        Assert.Equal("4242", method.Last4);
    }

    [Theory]
    [InlineData("\"paymentMethod\":null")]
    [InlineData("\"paymentMethod\":{\"brand\":null,\"last4\":null}")]
    public void AChargeEventWithANullCardOrNullCardFieldsStillParses(string paymentMethod)
    {
        var body = OneOffChargeBody.Replace("\"paymentMethod\":{\"brand\":\"visa\",\"last4\":\"4242\"}", paymentMethod, StringComparison.Ordinal);
        Assert.NotEqual(OneOffChargeBody, body);

        var charge = Parse(body).Charge!;

        Assert.Null(charge.PaymentMethod?.Brand);
        Assert.Null(charge.PaymentMethod?.Last4);
    }

    [Theory]
    [InlineData("\"visa 4242\"", JsonValueKind.String)]
    [InlineData("4242", JsonValueKind.Number)]
    [InlineData("[\"visa\",\"4242\"]", JsonValueKind.Array)]
    [InlineData("true", JsonValueKind.True)]
    public void AChargeEventWhoseCardIsNotAnObjectStillParsesWithNoTypedCard(string paymentMethod, JsonValueKind sentKind)
    {
        var charge = Parse(WithPaymentMethod(paymentMethod)).Charge!;

        Assert.Null(charge.PaymentMethod);
        Assert.Equal("ch_44444444444444448444444444444444", charge.ChargeId);
        Assert.Equal(990, charge.Amount);
        Assert.Equal(sentKind, charge.Raw.GetProperty("paymentMethod").ValueKind);
    }

    [Theory]
    [InlineData("{\"brand\":\"visa\",\"last4\":4242}", "visa", null)]
    [InlineData("{\"brand\":{\"name\":\"visa\"},\"last4\":\"4242\"}", null, "4242")]
    [InlineData("{\"brand\":[\"visa\"],\"last4\":[4,2,4,2]}", null, null)]
    public void AChargeEventWithAWrongTypedCardFieldKeepsTheOtherField(string paymentMethod, string? brand, string? last4)
    {
        var charge = Parse(WithPaymentMethod(paymentMethod)).Charge!;

        var method = Assert.IsType<ChargeEventPaymentMethod>(charge.PaymentMethod);
        Assert.Equal(brand, method.Brand);
        Assert.Equal(last4, method.Last4);
        Assert.Equal(990, charge.Amount);
        Assert.Equal(JsonValueKind.Object, charge.Raw.GetProperty("paymentMethod").ValueKind);
    }

    private static string WithPaymentMethod(string paymentMethod)
    {
        var body = OneOffChargeBody.Replace("{\"brand\":\"visa\",\"last4\":\"4242\"}", paymentMethod, StringComparison.Ordinal);
        Assert.NotEqual(OneOffChargeBody, body);
        return body;
    }

    [Fact]
    public void APaymentEventWithAWrongTypedFieldVerifiesWithNoTypedData()
    {
        var evt = Parse(WithField(PaymentBody, "\"amount\":8440", "\"amount\":\"ten\""));

        Assert.Equal(WebhookEventTypes.PaymentSucceeded, evt.Type);
        Assert.Equal("2026-09-25", evt.ApiVersion);
        Assert.Null(evt.Payment);
        Assert.Equal("ten", evt.Data.GetProperty("amount").GetString());
    }

    [Fact]
    public void AVerificationEventWithAWrongTypedFieldVerifiesWithNoTypedData()
    {
        var evt = Parse(WithField(VerificationSucceededBody, "\"verifyOnly\":true", "\"verifyOnly\":\"yes\""));

        Assert.Equal(WebhookEventTypes.VerificationSucceeded, evt.Type);
        Assert.Null(evt.Payment);
        Assert.Equal("yes", evt.Data.GetProperty("verifyOnly").GetString());
    }

    [Fact]
    public void AnAgreementEventWithAWrongTypedFieldVerifiesWithNoTypedData()
    {
        var evt = Parse(WithField(AgreementBody, "\"sequence\":3", "\"sequence\":\"three\""));

        Assert.Equal(WebhookEventTypes.AgreementPastDue, evt.Type);
        Assert.Null(evt.Agreement);
        Assert.Equal("three", evt.Data.GetProperty("sequence").GetString());
    }

    [Fact]
    public void AChargeEventWithAWrongTypedFieldVerifiesWithNoTypedData()
    {
        var evt = Parse(WithField(PlatformChargeBody, "\"periodNumber\":2", "\"periodNumber\":\"two\""));

        Assert.Equal(WebhookEventTypes.ChargeRetrying, evt.Type);
        Assert.Null(evt.Charge);
        Assert.Equal("two", evt.Data.GetProperty("periodNumber").GetString());
        Assert.Equal(JsonValueKind.Object, evt.Raw.GetProperty("data").ValueKind);
    }

    private static string WithField(string body, string field, string replacement)
    {
        var changed = body.Replace(field, replacement, StringComparison.Ordinal);
        Assert.NotEqual(body, changed);
        return changed;
    }

    [Fact]
    public void ASequenceOfZeroIsKeptAsZero()
    {
        var body = AgreementBody.Replace("\"sequence\":3", "\"sequence\":0", StringComparison.Ordinal);
        Assert.NotEqual(AgreementBody, body);

        Assert.Equal(0, Parse(body).Agreement!.Sequence);
    }

    [Fact]
    public void AnOldAgreementPayloadWithoutTheNewFieldsStillParses()
    {
        var evt = Parse(OldAgreementBody);

        Assert.Null(evt.ApiVersion);
        Assert.Equal(new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.Zero), evt.CreatedAt);
        var agreement = evt.Agreement!;
        Assert.Null(agreement.Sequence);
        Assert.Equal("active", agreement.Status);
        Assert.Equal(12, agreement.PeriodCount);
    }

    [Fact]
    public void AnOldChargePayloadWithoutTheNewFieldsStillParses()
    {
        var evt = Parse(OldChargeBody);

        Assert.Null(evt.ApiVersion);
        var charge = evt.Charge!;
        Assert.Null(charge.Sequence);
        Assert.Equal(DeclineClasses.Hard, charge.DeclineClass);
        Assert.Equal("ch_44444444444444448444444444444444", charge.OrderingKey);
    }

    [Fact]
    public void AnUnknownFieldIsIgnored()
    {
        var body = PaymentBody.Replace("\"apiVersion\"", "\"futureField\":{\"x\":1},\"apiVersion\"", StringComparison.Ordinal);

        Assert.Equal("2026-09-25", Parse(body).ApiVersion);
    }

    /// <summary>The signature is checked before a single byte is parsed.</summary>
    [Fact]
    public void ABadSignatureFailsBeforeTheBodyIsRead()
    {
        const string NotJson = "not json at all";
        var header = Sign("something else");

        var error = Assert.Throws<DominaiteWebhookException>(
            () => Webhooks.VerifyAndParse(NotJson, header, Secret, Webhooks.DefaultToleranceSeconds, Timestamp));

        Assert.Equal(WebhookFailureReason.SignatureMismatch, error.Reason);
    }

    [Fact]
    public void AStaleDeliveryFailsBeforeTheBodyIsRead()
    {
        var error = Assert.Throws<DominaiteWebhookException>(() => Webhooks.VerifyAndParse(
            PaymentBody, Sign(PaymentBody), Secret, Webhooks.DefaultToleranceSeconds, Timestamp + 301));

        Assert.Equal(WebhookFailureReason.TimestampOutOfTolerance, error.Reason);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"type":"payment.succeeded","data":{}}""")]
    [InlineData("""{"id":"x","type":"payment.succeeded","createdAt":"yesterday","data":{}}""")]
    public void ASignedBodyThatIsNotAnEnvelopeIsMalformedPayload(string body)
    {
        var error = Assert.Throws<DominaiteWebhookException>(() => Parse(body));

        Assert.Equal(WebhookFailureReason.MalformedPayload, error.Reason);
    }

    [Fact]
    public void TheByteOverloadReadsTheSameEvent()
    {
        var evt = Webhooks.VerifyAndParse(
            Encoding.UTF8.GetBytes(AgreementBody), Sign(AgreementBody), Secret, Webhooks.DefaultToleranceSeconds, Timestamp);

        Assert.Equal(3, evt.Agreement!.Sequence);
    }
}
