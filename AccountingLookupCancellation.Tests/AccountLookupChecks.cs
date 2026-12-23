using System.Reflection;
using System.Text.Json;
using AccountingService.API.Controllers;
using AccountingService.API.Models;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

// These controller checks use service doubles and never connect to the Finance database.
internal static class AccountLookupChecks
{
    public static async Task RunAsync(
        Exception sqlCancellation,
        Exception sqlTimeout,
        Exception sqlFailure,
        Exception abortedBatch,
        Exception mixedTimeout,
        CancellationToken cancelledToken)
    {
        foreach (var endpoint in new[] { "companies", "chart", "dashboard" })
        {
            async Task<IActionResult> Lookup(Exception? error, CancellationToken token)
            {
                var service = DispatchProxy.Create<IAccountService, CompanyServiceProxy>();
                var proxy = (CompanyServiceProxy)(object)service;
                proxy.Error = error;
                var http = new DefaultHttpContext { RequestAborted = token };
                http.Items[typeof(AccountsAccessFilter)] = new LedgerAccess(200, false, [2])
                {
                    CreatableCompanyIds = [2],
                    EditableCompanyIds = []
                };
                var controller = new AccountsController(service, null!, NullLogger<AccountsController>.Instance)
                {
                    ControllerContext = new ControllerContext { HttpContext = http }
                };
                var response = await (endpoint switch
                {
                    "chart" => controller.ChartCompanies(token),
                    "dashboard" => controller.DashboardCompanies(token),
                    _ => controller.GetCompanies(token)
                });
                Check(proxy.Token == token, endpoint + " forwards the request cancellation token");
                return response;
            }

            Check(await Lookup(new TaskCanceledException(), cancelledToken) is StatusCodeResult { StatusCode: 499 },
                endpoint + " handles abandoned requests without an unhandled cancellation");
            Check(await Lookup(sqlCancellation, cancelledToken) is StatusCodeResult { StatusCode: 499 },
                endpoint + " handles cancelled SQL commands");
            Check(await Lookup(abortedBatch, cancelledToken) is StatusCodeResult { StatusCode: 499 },
                endpoint + " handles the SQL batch-aborted cancellation observed on the live connection");
            Check(await Lookup(abortedBatch, CancellationToken.None) is ObjectResult { StatusCode: 503 },
                endpoint + " does not hide batch-aborted SQL errors on active requests");
            Check(await Lookup(mixedTimeout, cancelledToken) is ObjectResult { StatusCode: 503 },
                endpoint + " does not hide a timeout mixed with a cancellation message");
            Check(await Lookup(sqlTimeout, cancelledToken) is ObjectResult { StatusCode: 503 },
                endpoint + " keeps real SQL timeouts visible as database-unavailable responses");
            Check(await Lookup(sqlFailure, CancellationToken.None) is ObjectResult { StatusCode: 503 },
                endpoint + " keeps SQL failures visible as database-unavailable responses");
            Check(await Lookup(new TaskCanceledException(), CancellationToken.None) is ObjectResult { StatusCode: 500 },
                endpoint + " does not mislabel an unrelated cancellation as an abandoned request");

            var success = await Lookup(null, CancellationToken.None) as OkObjectResult
                ?? throw new InvalidOperationException("Company lookup failed after cancellation.");
            var rows = JsonSerializer.SerializeToElement(success.Value);
            Check(rows.GetArrayLength() == 1 && rows[0].GetProperty("Id").GetInt32() == 2,
                endpoint + " still returns only authorized companies on successful requests");
            if (endpoint == "chart")
            {
                Check(rows[0].GetProperty("canCreate").GetBoolean() && !rows[0].GetProperty("canEdit").GetBoolean(),
                    "Chart company lookup preserves individual create and edit permissions");
            }
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL: " + description);
        }
        Console.WriteLine("PASS: " + description);
    }

    public class CompanyServiceProxy : DispatchProxy
    {
        public Exception? Error { get; set; }
        public CancellationToken Token { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method?.Name != nameof(IAccountService.GetCompaniesAsync))
            {
                throw new InvalidOperationException("Unexpected service call: " + method?.Name);
            }
            Token = (CancellationToken)arguments![0]!;
            if (Error != null)
            {
                return Task.FromException<List<AccountingCompanyLookup>>(Error);
            }
            return Task.FromResult(new List<AccountingCompanyLookup>
            {
                new() { Id = 1, Name = "Other company", Country = "IN", Currency = "INR" },
                new() { Id = 2, Name = "Allowed company", Country = "IN", Currency = "INR" }
            });
        }
    }
}
