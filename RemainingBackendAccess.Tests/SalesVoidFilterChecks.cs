extern alias SalesApi;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using SalesContext = SalesApi::SalesInvoiceService.API.Data.SalesInvoiceDbContext;
using DocumentFilter = SalesApi::SalesInvoiceService.API.Services.SalesDocumentAccessFilter;

internal static class SalesVoidFilterChecks
{
    public static async Task RunAsync(IServiceProvider provider, Action<bool, string> check)
    {
        foreach (var scenario in new[]
        {
            (Identity: "", Id: 1, Expected: 401),
            (Identity: "reader", Id: 1, Expected: 403),
            (Identity: "voider", Id: 1, Expected: 200),
            (Identity: "voider", Id: 2, Expected: 404)
        })
        {
            using var scope = provider.CreateScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers["X-Test-Identity"] = scenario.Identity;
            http.Request.Headers["X-Test-Page"] = "/sales/payments";
            var accessor = provider.GetRequiredService<IHttpContextAccessor>();
            accessor.HttpContext = http;
            try
            {
                var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
                var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?> { ["paymentId"] = scenario.Id }, new object());
                var entered = false;
                await new DocumentFilter("/sales/payments", "void", "payment", scope.ServiceProvider.GetRequiredService<SalesContext>())
                    .OnActionExecutionAsync(executing, () =>
                    {
                        entered = true;
                        return Task.FromResult(new ActionExecutedContext(action, [], new object()));
                    });
                var actual = entered ? 200 : executing.Result is StatusCodeResult result ? result.StatusCode : 0;
                check(actual == scenario.Expected, "Void requires its saved action and the payment's actual company: " + scenario.Expected);
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }
    }
}
