using System.Net;
using System.Text;
using System.Text.Json;
using Dominaite.MerchantSdk.Tests.Support;
using Xunit;

namespace Dominaite.MerchantSdk.Tests;

/// <summary>
/// Register payments: create, read with the long poll, and the wait helper. The wait helper runs
/// on a manual clock and an injected sleep, so nothing here waits for real except the timeout test.
/// </summary>
public class TerminalPaymentTests
{
    private const string KeyId = "dmk_0123456789abcdef0123456789abcdef";
    private const string Secret = "dms_0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string PaymentId = "3f2b8c1e-9a4d-4e6f-8b7a-1c2d3e4f5a6b";
    private const string SaleKey = "terminal-receipt-1042-10100-EUR";
    private const string Path = "/merchant-api/terminal-payments";

    private static string Payment(string status, string extra = "")
        => $$$"""{"success":true,"data":{"id":"{{{PaymentId}}}","status":"{{{status}}}","tid":"T0001234","amount":10100,"currency":"EUR","reference":"receipt-1042","terminalReference":"TP0123456789ABCDEF","createdAt":"2026-12-01T10:00:00Z","expiresAt":"2026-12-01T10:01:30Z"{{{extra}}}}}""";

    private static string Refused(int status, string code, string message = "refused")
        => $$$"""{"success":false,"error":{"code":"{{{code}}}","message":"{{{message}}}","statusCode":{{{status}}}}}""";

    private static TerminalPaymentRequest Sale() => new()
    {
        Tid = "T0001234",
        Amount = 10100,
        Currency = "EUR",
        Reference = "receipt-1042",
        IdempotencyKey = SaleKey,
    };

    private static JsonElement Contract()
        => JsonDocument.Parse(File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "terminal-payments-contract.json")))
            .RootElement.Clone();

    private static List<string> Strings(JsonElement array)
        => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    /// <summary>A clock the tests move by hand.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _milliseconds;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Read(ref this._milliseconds);

        public void Advance(TimeSpan time) => Interlocked.Add(ref this._milliseconds, (long)time.TotalMilliseconds);
    }

    private sealed record Sent(string Method, string PathAndQuery, string Body, Dictionary<string, string> Headers)
    {
        public string? Header(string name) => this.Headers.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>
    /// Answers each request with the next step and repeats the last one. Each answer takes
    /// <c>readTime</c> on the manual clock, like a long poll that ran to its end.
    /// </summary>
    private sealed class ScriptedHandler(ManualClock clock, TimeSpan readTime, params (int Status, string Body)[] steps) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
            this.Requests.Add(new Sent(request.Method.Method, request.RequestUri!.PathAndQuery, body, headers));
            clock.Advance(readTime);

            var step = steps[Math.Min(this.Requests.Count - 1, steps.Length - 1)];
            return new HttpResponseMessage((HttpStatusCode)step.Status)
            {
                Content = new StringContent(step.Body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class Rig
    {
        public Rig(TimeSpan readTime, int maxRetries, params (int Status, string Body)[] steps)
        {
            this.Clock = new ManualClock();
            this.Handler = new ScriptedHandler(this.Clock, readTime, steps);
            this.Client = new DominaiteClient(KeyId, Secret, new DominaiteClientOptions
            {
                BaseUrl = "https://merchant-api.test/api",
                HttpClient = new HttpClient(this.Handler),
                MaxRetries = maxRetries,
                TimeProvider = this.Clock,
                Sleep = (wait, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    this.Sleeps.Add(wait);
                    this.Clock.Advance(wait);
                    return Task.CompletedTask;
                },
                Random = () => 0,
                OnWarning = _ => { },
            });
        }

        public ManualClock Clock { get; }

        public ScriptedHandler Handler { get; }

        public DominaiteClient Client { get; }

        public List<TimeSpan> Sleeps { get; } = [];

        public List<string> Queries => [.. this.Handler.Requests.Select(sent => sent.PathAndQuery.Contains('?', StringComparison.Ordinal) ? sent.PathAndQuery[(sent.PathAndQuery.IndexOf('?', StringComparison.Ordinal) + 1)..] : string.Empty)];
    }

    private static Rig Script(params (int Status, string Body)[] steps) => new(TimeSpan.Zero, 0, steps);

    private static void AssertSignatureMatches(RecordedRequest sent, string canonicalPath, string idempotencyKey)
    {
        var expected = RequestSigner.Sign(new SignatureInput
        {
            Secret = Secret,
            Timestamp = sent.Header("X-Timestamp")!,
            Method = sent.Method,
            Path = canonicalPath,
            IdempotencyKey = idempotencyKey,
            Body = sent.Body,
        });

        Assert.Equal(expected, sent.Header("X-Signature"));
    }

    [Fact]
    public async Task CreateSendsTheSaleToTheTerminalPaymentsPathSignedWithItsKey()
    {
        using var server = new MockServer(Reply.Raw(201, Payment("pending")));
        using var client = new DominaiteClient(KeyId, Secret, new DominaiteClientOptions { BaseUrl = server.BaseUrl, Timeout = TimeSpan.FromSeconds(10) });

        var payment = await client.CreateTerminalPaymentAsync(Sale());

        var sent = server.LastRequest;
        Assert.Equal("POST", sent.Method);
        Assert.Equal("/api" + Contract().GetProperty("createPath").GetString(), sent.Path);
        Assert.Equal(Path, DominaiteClient.TerminalPaymentsPath);
        Assert.Equal("""{"tid":"T0001234","amount":10100,"currency":"EUR","reference":"receipt-1042"}""", sent.Body);
        Assert.Equal(SaleKey, sent.Header("Idempotency-Key"));
        AssertSignatureMatches(sent, Path, SaleKey);

        Assert.Equal(PaymentId, payment.Id);
        Assert.Equal(TerminalPaymentStatuses.Pending, payment.Status);
        Assert.Equal(10100, payment.Amount);
        Assert.Equal("receipt-1042", payment.Reference);
        Assert.Equal("TP0123456789ABCDEF", payment.TerminalReference);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 1, 30, TimeSpan.Zero), payment.ExpiresAt);
        Assert.Null(payment.ClaimedAt);
        Assert.Null(payment.Result);
        Assert.Null(payment.Transaction);
        Assert.False(payment.IsFinal);
    }

    [Fact]
    public async Task ACancelledPaymentExposesItsCancelReasonOnTheCreateReplayAndRead()
    {
        var cancelled = Payment("cancelled", ",\"cancelReason\":\"TERMINAL_PAYMENT_DEVICE_OFFLINE\"");
        var rig = Script((201, cancelled), (200, cancelled), (200, cancelled));

        var created = await rig.Client.CreateTerminalPaymentAsync(Sale());
        var replay = await rig.Client.CreateTerminalPaymentAsync(Sale());
        var read = await rig.Client.GetTerminalPaymentAsync(PaymentId);

        Assert.Equal("TERMINAL_PAYMENT_DEVICE_OFFLINE", created.CancelReason);
        Assert.Equal("TERMINAL_PAYMENT_DEVICE_OFFLINE", replay.CancelReason);
        Assert.Equal("TERMINAL_PAYMENT_DEVICE_OFFLINE", read.CancelReason);
    }

    [Fact]
    public async Task ACancelReasonThisSdkDoesNotKnowIsPassedOnAndAPaymentWithoutOneGivesNull()
    {
        var rig = Script(
            (200, Payment("cancelled", ",\"cancelReason\":\"SOME_CODE_FROM_LATER\"")),
            (200, Payment("pending")));

        var unknown = await rig.Client.GetTerminalPaymentAsync(PaymentId);
        var plain = await rig.Client.GetTerminalPaymentAsync(PaymentId);

        Assert.Equal("SOME_CODE_FROM_LATER", unknown.CancelReason);
        Assert.True(unknown.IsFinal);
        Assert.Null(plain.CancelReason);
    }

    [Fact]
    public async Task AReplayOfTheSameKeySendsTheSameBytes()
    {
        var rig = Script((201, Payment("pending")), (200, Payment("pending")));

        var first = await rig.Client.CreateTerminalPaymentAsync(Sale());
        var replay = await rig.Client.CreateTerminalPaymentAsync(Sale());

        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(rig.Handler.Requests[0].Body, rig.Handler.Requests[1].Body);
        Assert.Equal(rig.Handler.Requests[0].Header("Idempotency-Key"), rig.Handler.Requests[1].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task ABadSaleIsRefusedBeforeSending()
    {
        var rig = Script((201, Payment("pending")));
        var bad = new List<Action<TerminalPaymentRequest>>
        {
            r => r.IdempotencyKey = null,
            r => r.Tid = "",
            r => r.Tid = new string('T', 51),
            r => r.Amount = 0,
            r => r.Currency = "eur",
            r => r.Reference = new string('r', 65),
        };

        foreach (var change in bad)
        {
            var request = Sale();
            change(request);
            await Assert.ThrowsAsync<DominaiteValidationException>(() => rig.Client.CreateTerminalPaymentAsync(request));
        }

        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task AReadPutsWaitSecondsInTheQueryAndNotInTheSignature()
    {
        using var server = new MockServer(Reply.Raw(200, Payment("claimed")), Reply.Raw(200, Payment("claimed")));
        using var client = new DominaiteClient(KeyId, Secret, new DominaiteClientOptions { BaseUrl = server.BaseUrl, Timeout = TimeSpan.FromSeconds(10) });

        var payment = await client.GetTerminalPaymentAsync(PaymentId.ToUpperInvariant(), 25);
        await client.GetTerminalPaymentAsync(PaymentId);

        var path = Contract().GetProperty("statusPathTemplate").GetString()!.Replace("{id}", PaymentId, StringComparison.Ordinal);
        Assert.Equal(TerminalPaymentStatuses.Claimed, payment.Status);
        var first = server.Requests[0];
        Assert.Equal("GET", first.Method);
        Assert.Equal("/api" + path, first.Path);
        Assert.Equal("waitSeconds=25", first.Query);
        Assert.Null(first.Header("Idempotency-Key"));
        AssertSignatureMatches(first, path, string.Empty);
        Assert.Equal(string.Empty, server.Requests[1].Query);
    }

    [Theory]
    [InlineData("26")]
    [InlineData("-1")]
    [InlineData("not-a-uuid")]
    public async Task AReadWithABadWaitOrIdIsRefusedBeforeSending(string bad)
    {
        var rig = Script((200, Payment("pending")));

        if (bad == "not-a-uuid")
        {
            await Assert.ThrowsAsync<DominaiteValidationException>(() => rig.Client.GetTerminalPaymentAsync(bad));
        }
        else
        {
            await Assert.ThrowsAsync<DominaiteValidationException>(() => rig.Client.GetTerminalPaymentAsync(PaymentId, int.Parse(bad, System.Globalization.CultureInfo.InvariantCulture)));
        }

        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task TheLongPollIsNotCutByASmallClientTimeoutButAPlainReadIs()
    {
        // The answer takes 600 ms; the client timeout is 200 ms.
        using var server = new MockServer(
            new Reply { Status = 200, Body = Payment("pending"), Delay = TimeSpan.FromMilliseconds(600) },
            new Reply { Status = 200, Body = Payment("pending"), Delay = TimeSpan.FromMilliseconds(600) });
        using var client = new DominaiteClient(KeyId, Secret, new DominaiteClientOptions
        {
            BaseUrl = server.BaseUrl,
            Timeout = TimeSpan.FromMilliseconds(200),
            MaxRetries = 0,
        });

        var payment = await client.GetTerminalPaymentAsync(PaymentId, 1);
        Assert.Equal(PaymentId, payment.Id);

        await Assert.ThrowsAsync<DominaiteTransportException>(() => client.GetTerminalPaymentAsync(PaymentId));
    }

    private static DominaiteClient OwnClient(MockServer server, TimeSpan timeout)
        => new(KeyId, Secret, new DominaiteClientOptions { BaseUrl = server.BaseUrl, Timeout = timeout });

    [Fact]
    public async Task ACallerCancelDuringTheRequestOnTheSdksOwnClientCarriesTheCallersTokenAndIsNotRetried()
    {
        // No HttpClient is supplied, so the SDK's per-attempt linked source is on the path.
        using var server = new MockServer(new Reply { Status = 200, Body = Payment("pending"), Delay = TimeSpan.FromMilliseconds(1500) });
        using var client = OwnClient(server, TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetTerminalPaymentAsync(PaymentId, cancellationToken: cancel.Token));

        Assert.IsType<TaskCanceledException>(error);
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ACallerCancelDuringTheLongPollOfTheWaitHelperCarriesTheCallersToken()
    {
        using var server = new MockServer(new Reply { Status = 200, Body = Payment("claimed"), Delay = TimeSpan.FromMilliseconds(1500) });
        using var client = OwnClient(server, TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.WaitForTerminalPaymentAsync(PaymentId, cancellationToken: cancel.Token));

        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ATimeoutOnTheSdksOwnClientIsATransportExceptionWithATimeoutInside()
    {
        using var server = new MockServer(new Reply { Status = 200, Body = Payment("pending"), Delay = TimeSpan.FromMilliseconds(1500) });
        using var client = new DominaiteClient(KeyId, Secret, new DominaiteClientOptions
        {
            BaseUrl = server.BaseUrl,
            Timeout = TimeSpan.FromMilliseconds(200),
            MaxRetries = 0,
        });

        var error = await Assert.ThrowsAsync<DominaiteTransportException>(() => client.GetTerminalPaymentAsync(PaymentId));

        Assert.Equal("The Dominaite API did not answer in time; retry with the same idempotency key.", error.Message);
        var chain = new List<Exception>();
        for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
        {
            chain.Add(inner);
        }

        Assert.IsType<TaskCanceledException>(chain[0]);
        Assert.Contains(chain, item => item is TimeoutException);
    }

    [Fact]
    public async Task WaitLoopsTheLongPollUntilTheStatusIsFinal()
    {
        var rig = Script(
            (200, Payment("pending")),
            (200, Payment("claimed")),
            (200, Payment("claimed")),
            (200, Payment("approved", ""","transaction":{"id":"txn-1","status":"succeeded","linkedAt":"2026-12-01T10:00:09Z"}""")));

        var payment = await rig.Client.WaitForTerminalPaymentAsync(PaymentId);

        Assert.Equal(TerminalPaymentStatuses.Approved, payment.Status);
        Assert.True(payment.IsFinal);
        Assert.Equal("txn-1", payment.Transaction!.Id);
        Assert.Equal("succeeded", payment.Transaction.Status);
        Assert.Equal(4, rig.Handler.Requests.Count);
        Assert.All(rig.Queries, query => Assert.Equal("waitSeconds=25", query));
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("declined")]
    [InlineData("unknown")]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task WaitReturnsEveryFinalStatusAndNeverThrowsForOne(string status)
    {
        var rig = Script((200, Payment("claimed")), (200, Payment(status, ",\"result\":{}")));

        var payment = await rig.Client.WaitForTerminalPaymentAsync(PaymentId);

        Assert.Equal(status, payment.Status);
        Assert.True(payment.IsFinal);
        Assert.Equal(2, rig.Handler.Requests.Count);
        Assert.NotNull(payment.Result);
    }

    [Fact]
    public async Task WaitStopsAtItsLimitAndReturnsTheLastPaymentRead()
    {
        var rig = new Rig(TimeSpan.FromSeconds(25), 0, (200, Payment("claimed")));

        var payment = await rig.Client.WaitForTerminalPaymentAsync(PaymentId, TimeSpan.FromSeconds(60));

        Assert.Equal(TerminalPaymentStatuses.Claimed, payment.Status);
        Assert.False(payment.IsFinal);

        // A poll never holds longer than the time that is left.
        Assert.Equal(["waitSeconds=25", "waitSeconds=25", "waitSeconds=10"], rig.Queries);
    }

    [Fact]
    public async Task ALimitOfZeroReadsOnce()
    {
        var rig = Script((200, Payment("claimed")));

        var payment = await rig.Client.WaitForTerminalPaymentAsync(PaymentId, TimeSpan.Zero);

        Assert.Equal(TerminalPaymentStatuses.Claimed, payment.Status);
        Assert.Equal(["waitSeconds=0"], rig.Queries);
    }

    [Fact]
    public async Task AReadThatReturnsAtOnceWithoutAFinalStatusIsFollowedByAPause()
    {
        var rig = Script((200, Payment("pending")));

        await rig.Client.WaitForTerminalPaymentAsync(PaymentId, TimeSpan.FromSeconds(3));

        Assert.Equal(3, rig.Sleeps.Count);
        Assert.All(rig.Sleeps, wait => Assert.Equal(TimeSpan.FromSeconds(1), wait));
    }

    [Fact]
    public async Task CancellingDuringTheWaitEndsIt()
    {
        var rig = Script((200, Payment("pending")));
        using var cancel = new CancellationTokenSource();
        using var client = new DominaiteClient(KeyId, Secret, new DominaiteClientOptions
        {
            BaseUrl = "https://merchant-api.test/api",
            HttpClient = new HttpClient(rig.Handler),
            TimeProvider = rig.Clock,
            Sleep = (_, token) =>
            {
                cancel.Cancel();
                return Task.Delay(Timeout.Infinite, token);
            },
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.WaitForTerminalPaymentAsync(PaymentId, cancellationToken: cancel.Token));

        Assert.Single(rig.Handler.Requests);
    }

    [Fact]
    public async Task AReadThatFailsInTheMiddleOfTheWaitPropagatesItsError()
    {
        var rig = Script((200, Payment("claimed")), (500, "<html>down</html>"));

        await Assert.ThrowsAsync<DominaiteTransportException>(() => rig.Client.WaitForTerminalPaymentAsync(PaymentId));

        Assert.Equal(2, rig.Handler.Requests.Count);
    }

    [Fact]
    public async Task ATerminalBusyAnswerSurfacesWithItsCodeAndIsSentOnce()
    {
        var rig = new Rig(TimeSpan.Zero, 2, (409, Refused(409, "TERMINAL_BUSY", "Another request is on this terminal.")));

        var error = await Assert.ThrowsAsync<DominaiteTerminalPaymentException>(() => rig.Client.CreateTerminalPaymentAsync(Sale()));

        Assert.Equal(TerminalPaymentErrorCodes.TerminalBusy, error.Code);
        Assert.Equal(409, error.HttpStatus);
        Assert.True(error.IsRetryable);
        Assert.Equal(SaleKey, error.IdempotencyKey);
        Assert.Equal("Another request is on this terminal.", error.Message);
        Assert.Single(rig.Handler.Requests);
    }

    [Fact]
    public async Task ServiceUnavailableIsRetriedWithTheSameKeyAndBody()
    {
        var rig = new Rig(TimeSpan.Zero, 2, (503, Refused(503, "SERVICE_UNAVAILABLE")), (201, Payment("pending")));

        var payment = await rig.Client.CreateTerminalPaymentAsync(Sale());

        Assert.Equal(PaymentId, payment.Id);
        Assert.Equal(2, rig.Handler.Requests.Count);
        Assert.Equal(rig.Handler.Requests[0].Body, rig.Handler.Requests[1].Body);
        Assert.Equal(SaleKey, rig.Handler.Requests[1].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task IdentityUnavailableIsTheRoutesOwnAnswerAndIsNotRetried()
    {
        var rig = new Rig(TimeSpan.Zero, 2, (503, Refused(503, "IDENTITY_UNAVAILABLE")), (201, Payment("pending")));

        var error = await Assert.ThrowsAsync<DominaiteTerminalPaymentException>(() => rig.Client.CreateTerminalPaymentAsync(Sale()));

        Assert.Equal(TerminalPaymentErrorCodes.IdentityUnavailable, error.Code);
        Assert.False(error.IsRetryable);
        Assert.Single(rig.Handler.Requests);
    }

    [Fact]
    public async Task EveryOutcomeOfTheContractArrivesAsTheClassTheReadmePromises()
    {
        foreach (var outcome in Contract().GetProperty("outcomes").EnumerateArray())
        {
            var code = outcome.GetProperty("code").GetString()!;
            var status = outcome.GetProperty("httpStatus").GetInt32();
            var retry = outcome.GetProperty("retry").GetBoolean();
            var rig = new Rig(TimeSpan.Zero, 1, (status, Refused(status, code)));
            var label = $"{code} ({status})";

            var error = await Assert.ThrowsAnyAsync<DominaiteException>(() => rig.Client.CreateTerminalPaymentAsync(Sale()));

            Assert.Equal(code, error.Code);
            Assert.Equal(retry, error.IsRetryable);
            if (status == 403)
            {
                Assert.IsType<DominaitePermissionException>(error);
                Assert.Single(rig.Handler.Requests);
            }
            else if (code == TerminalPaymentErrorCodes.ServiceUnavailable)
            {
                Assert.IsType<DominaiteTransportException>(error);
                Assert.True(rig.Handler.Requests.Count == 2, $"{label} is retried with the same key");
            }
            else
            {
                var typed = Assert.IsType<DominaiteTerminalPaymentException>(error);
                Assert.Equal(status, typed.HttpStatus);
                Assert.True(rig.Handler.Requests.Count == 1, $"{label} is not sent again");
            }
        }
    }

    [Fact]
    public async Task ANotEnabledAnswerSaysWhereToSwitchItOn()
    {
        var rig = Script((403, Refused(403, "TERMINAL_PAYMENTS_NOT_ENABLED")));

        var error = await Assert.ThrowsAsync<DominaitePermissionException>(() => rig.Client.CreateTerminalPaymentAsync(Sale()));

        Assert.Equal(403, error.HttpStatus);
        Assert.Contains("location", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingPaymentOnAReadIsATerminalPaymentException_AndAPlain404IsNot()
    {
        var coded = Script((404, Refused(404, "TERMINAL_PAYMENT_NOT_FOUND")));
        var error = await Assert.ThrowsAsync<DominaiteTerminalPaymentException>(() => coded.Client.GetTerminalPaymentAsync(PaymentId));
        Assert.Equal(TerminalPaymentErrorCodes.TerminalPaymentNotFound, error.Code);
        Assert.False(error.IsRetryable);

        // Terminal payments are off for the platform: a 404 with no code.
        var plain = Script((404, """{"success":false}"""));
        await Assert.ThrowsAsync<DominaiteApiException>(() => plain.Client.CreateTerminalPaymentAsync(Sale()));
    }

    [Fact]
    public async Task AStatusThisSdkDoesNotKnowComesBackAsSentAndKeepsTheWaitGoing()
    {
        var future = Payment("on_hold", ""","futureField":{"nested":true},"result":{"resultCode":"00"}""");
        var rig = Script((201, future), (200, future), (200, future), (200, Payment("approved")));

        var created = await rig.Client.CreateTerminalPaymentAsync(Sale());
        Assert.Equal("on_hold", created.Status);
        Assert.False(created.IsFinal);
        Assert.True(created.Raw.GetProperty("futureField").GetProperty("nested").GetBoolean());
        Assert.Equal("00", created.Result!.ResultCode);
        Assert.Null(created.Result.AuthorizationCode);

        var read = await rig.Client.GetTerminalPaymentAsync(PaymentId);
        Assert.Equal("on_hold", read.Status);

        var waited = await rig.Client.WaitForTerminalPaymentAsync(PaymentId);
        Assert.Equal(TerminalPaymentStatuses.Approved, waited.Status);
        Assert.Equal(4, rig.Handler.Requests.Count);
    }

    [Theory]
    [InlineData("""{"success":true,"data":{"id":"3f2b8c1e-9a4d-4e6f-8b7a-1c2d3e4f5a6b"}}""")]
    [InlineData("""{"success":true,"data":{"status":"pending"}}""")]
    [InlineData("""{"success":true,"data":{"id":"3f2b8c1e-9a4d-4e6f-8b7a-1c2d3e4f5a6b","status":7}}""")]
    [InlineData("""{"success":true}""")]
    public async Task AnAnswerWithoutAnIdOrAStringStatusIsAnApiException(string body)
    {
        var rig = Script((200, body));

        await Assert.ThrowsAsync<DominaiteApiException>(() => rig.Client.GetTerminalPaymentAsync(PaymentId));
        await Assert.ThrowsAsync<DominaiteApiException>(() => rig.Client.WaitForTerminalPaymentAsync(PaymentId));
    }

    [Fact]
    public void TheStatusFinalStatusAndErrorCodeListsAreTheContractListsInOrder()
    {
        var contract = Contract();

        Assert.Equal(
            contract.GetProperty("statuses").EnumerateArray().Select(entry => entry.GetProperty("value").GetString()),
            TerminalPaymentStatuses.All);
        Assert.Equal(Strings(contract.GetProperty("finalStatuses")), TerminalPaymentStatuses.Final);
        Assert.Equal(
            contract.GetProperty("outcomes").EnumerateArray().Select(entry => entry.GetProperty("code").GetString()),
            TerminalPaymentErrorCodes.All);
        Assert.All(TerminalPaymentStatuses.Final, status => Assert.Contains(status, TerminalPaymentStatuses.All));
        Assert.Equal(25, contract.GetProperty("maxWaitSeconds").GetInt32());
        Assert.Contains(PermissionErrorCodes.TerminalPaymentsNotEnabled, PermissionErrorCodes.All);
    }

    [Fact]
    public void TheTerminalPaymentListsAreSeparateFromTheOnlineOnes()
    {
        Assert.Equal(
            ["pending", "processing", "succeeded", "failed", "refunded", "partially_refunded", "cancelled", "disputed", "requires_capture", "abandoned"],
            TransactionStatuses.All);
        Assert.Equal(["pending", "processing", "succeeded", "failed"], RefundStatuses.All);

        // cancelled is in both lists with another meaning, so a terminal payment never uses IsTerminal.
        Assert.Contains("cancelled", TransactionStatuses.All);
        Assert.Contains("cancelled", TerminalPaymentStatuses.Final);
        foreach (var status in new[] { "claimed", "approved", "declined", "unknown", "expired" })
        {
            Assert.DoesNotContain(status, TransactionStatuses.All);
        }

        // An online status helper still answers as before for a value only terminal payments have.
        Assert.False(new CheckoutStatus { Status = "approved" }.IsTerminal);
        Assert.False(new CheckoutStatus { Status = "approved" }.IsPaid);
    }
}
