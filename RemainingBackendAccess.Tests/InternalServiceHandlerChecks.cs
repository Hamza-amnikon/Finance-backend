using System.Net;
using Microsoft.Extensions.Configuration;
using SparkFinance.Http;

internal static class InternalServiceHandlerChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Services:AccountingService:BaseUrl"] = "https://accounting.example.test/",
            ["InternalServiceAuthentication:ClientId"] = "isolated-worker",
            ["InternalServiceAuthentication:ApiKey"] = key
        }).Build();
        var terminal = new CaptureHandler();
        using var client = new HttpClient(new FinanceInternalServiceHandler(settings) { InnerHandler = terminal });
        using (var request = new HttpRequestMessage(HttpMethod.Post, "https://accounting.example.test/api/accounting-postings/sales-invoices"))
        {
            request.Headers.Add("X-Finance-Service", "caller-supplied");
            request.Headers.Add("X-Finance-Service-Key", "caller-supplied");
            using var response = await client.SendAsync(request);
            check(terminal.Identity == "isolated-worker" && terminal.Key == key,
                "Worker credentials come from server configuration, replacing supplied service headers");
        }
        using (var response = await client.GetAsync("https://accounting.example.test/api/accounts/lookups/companies"))
        {
            check(terminal.Identity == null && terminal.Key == null, "Posting credentials are not attached to company lookups");
        }
        var before = terminal.Calls;
        try
        {
            await client.PostAsync("https://other.example.test/api/accounting-postings/sales-invoices", null);
            throw new Exception("Unexpected credential forwarding.");
        }
        catch (HttpRequestException)
        {
            check(terminal.Calls == before, "Worker credentials cannot be sent to a different origin");
        }
        using var unconfigured = new HttpClient(new FinanceInternalServiceHandler(new ConfigurationBuilder().Build())
        {
            InnerHandler = terminal
        });
        try
        {
            await unconfigured.PostAsync("https://accounting.example.test/api/accounting-postings/sales-invoices", null);
            throw new Exception("Unexpected unconfigured worker access.");
        }
        catch (HttpRequestException)
        {
            check(terminal.Calls == before, "Unconfigured workers fail before sending a posting request");
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Identity { get; private set; }
        public string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Identity = request.Headers.TryGetValues("X-Finance-Service", out var identity) ? identity.Single() : null;
            Key = request.Headers.TryGetValues("X-Finance-Service-Key", out var key) ? key.Single() : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
