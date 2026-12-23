using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SalesInvoiceService.API.Controllers;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Services;
using SparkFinance.Http;

internal static class BranchCancellationChecks
{
    public static async Task RunAsync()
    {
        foreach (var purchaseOrder in new[] { false, true })
        {
            using var cancelled = new CancellationTokenSource();
            var service = new StubService(token =>
            {
                cancelled.Cancel();
                return Task.FromCanceled<BranchMaster?>(token);
            });
            Check(await InvokeAsync(service, purchaseOrder, cancelled.Token) is StatusCodeResult { StatusCode: 499 },
                "A cancelled branch lookup ends as HTTP 499");

            using var profileCancelled = new CancellationTokenSource();
            service = new StubService(token => Task.FromResult<BranchMaster?>(new BranchMaster { Id = 1, IsActive = true }),
                token =>
                {
                    profileCancelled.Cancel();
                    return Task.FromCanceled<BranchInvoiceProfileDto?>(token);
                });
            Check(await InvokeAsync(service, purchaseOrder, profileCancelled.Token) is StatusCodeResult { StatusCode: 499 },
                "Cancellation while loading profile details is handled");

            service = new StubService(token => Task.FromResult<BranchMaster?>(new BranchMaster { Id = 1, IsActive = true }));
            Check(await InvokeAsync(service, purchaseOrder, default) is OkObjectResult,
                "Successful branch profiles keep their existing response");

            service = new StubService(token => Task.FromResult<BranchMaster?>(null));
            Check(await InvokeAsync(service, purchaseOrder, default) is NotFoundObjectResult,
                "An unavailable branch still returns not found");

            foreach (var failure in new Exception[] { new TaskCanceledException(), new TimeoutException(), new InvalidOperationException("Database failure") })
            {
                service = new StubService(token => Task.FromException<BranchMaster?>(failure));
                try
                {
                    await InvokeAsync(service, purchaseOrder, default);
                }
                catch (Exception exception) when (ReferenceEquals(exception, failure))
                {
                    Check(true, "Unexpected cancellations and database errors are not hidden");
                    continue;
                }

                throw new InvalidOperationException("A real failure was incorrectly suppressed.");
            }
        }
    }

    private static Task<IActionResult> InvokeAsync(IBranchService service, bool purchaseOrder, CancellationToken token)
    {
        var controller = new BranchesController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Services:AccountingService:BaseUrl"] = "https://accounting.example.test"
        }).Build();
        var access = new FinanceCompanyAccess(new HttpClient(new ScopeHandler()), configuration,
            NullLogger<FinanceCompanyAccess>.Instance);
        return purchaseOrder
            ? controller.GetPurchaseOrderDocumentProfile("Turbhe", access, token)
            : controller.GetEstimateDocumentProfile("Turbhe", access, token);
    }

    private sealed class ScopeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { isAdmin = true, branches = Array.Empty<object>() })
            });
        }
    }

    private sealed class StubService(
        Func<CancellationToken, Task<BranchMaster?>> branch,
        Func<CancellationToken, Task<BranchInvoiceProfileDto?>>? profile = null) : IBranchService
    {
        public Task<BranchMaster?> GetByNameAsync(string name, CancellationToken token) => branch(token);

        public Task<BranchInvoiceProfileDto?> GetInvoiceProfileAsync(int id, CancellationToken token) =>
            profile?.Invoke(token) ?? Task.FromResult<BranchInvoiceProfileDto?>(new BranchInvoiceProfileDto());

        public Task<List<BranchMaster>> GetActiveAsync(CancellationToken token) => throw new NotSupportedException();

        public Task<BranchInvoiceProfileDto?> UpdateInvoiceProfileAsync(int id, UpdateBranchInvoiceProfileDto dto, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }
}
