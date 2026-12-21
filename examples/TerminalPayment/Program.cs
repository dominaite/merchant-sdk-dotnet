// Start a card payment on a terminal from a register, then wait for the result.
//
//   export DOMINAITE_TERMINAL_KEY_ID=dmk_...
//   export DOMINAITE_TERMINAL_SECRET=dms_...
//   export DOMINAITE_BASE_URL=https://api.staging.dominaite.com/payments   # required
//   dotnet run --project examples/TerminalPayment -- <tid> <amount in minor units> <currency>
using Dominaite.MerchantSdk;

var keyId = Environment.GetEnvironmentVariable("DOMINAITE_TERMINAL_KEY_ID");
var secret = Environment.GetEnvironmentVariable("DOMINAITE_TERMINAL_SECRET");
var baseUrl = Environment.GetEnvironmentVariable("DOMINAITE_BASE_URL");

if (string.IsNullOrEmpty(keyId) || string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(baseUrl)
    || args.Length != 3 || !long.TryParse(args[1], out var amount))
{
    Console.Error.WriteLine("Set DOMINAITE_TERMINAL_KEY_ID, DOMINAITE_TERMINAL_SECRET and DOMINAITE_BASE_URL,");
    Console.Error.WriteLine("then run: dotnet run --project examples/TerminalPayment -- <tid> <amount in minor units> <currency>");
    return 1;
}

using var client = new DominaiteClient(keyId, secret, new DominaiteClientOptions { BaseUrl = baseUrl });
var receipt = $"smoke-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

try
{
    var payment = await client.CreateTerminalPaymentAsync(new TerminalPaymentRequest
    {
        Tid = args[0],
        Amount = amount,
        Currency = args[2],
        Reference = receipt,
        // The order id carries the attempt: -a1 is attempt 1 of this sale, a new attempt is -a2.
        IdempotencyKey = IdempotencyKeys.ForOrder("terminal", $"{receipt}-a1", amount, args[2]),
    });
    Console.WriteLine($"started: {payment.Id} {payment.Status}");

    var result = await client.WaitForTerminalPaymentAsync(payment.Id);
    Console.WriteLine($"status: {result.Status}");
    if (result.Transaction is { } record)
    {
        Console.WriteLine($"payment record: {record.Id} {record.Status}");
    }

    if (result.Status == TerminalPaymentStatuses.Unknown)
    {
        Console.WriteLine("The card may be charged. Do not charge again. Read the payment again later.");
    }

    return 0;
}
catch (DominaiteTerminalPaymentException error)
{
    Console.Error.WriteLine($"refused: {error.Code} {error.Message}");
    return 1;
}
catch (DominaiteException error)
{
    Console.Error.WriteLine($"{error.GetType().Name}: {error.Message} {error.Code}");
    return 1;
}
