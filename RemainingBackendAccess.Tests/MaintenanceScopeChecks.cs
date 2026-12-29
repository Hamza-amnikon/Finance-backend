extern alias BankApi;

using System.Runtime.CompilerServices;
using AccountingService.API.Controllers;
using AccountingService.API.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Http;
using BankContext = BankApi::BankingService.API.Data.BankingDbContext;
using BankScope = BankApi::SparkFinance.Http.FinanceCompanyScope;
using BankPageFilter = BankApi::SparkFinance.Http.FinancePageAccessFilter;
using PaymentSync = BankApi::BankingService.API.Controllers.PaymentBankingController;
using ResolveDto = BankApi::BankingService.API.DTOs.ResolveReceivedPaymentDto;

internal static class MaintenanceScopeChecks
{
    public static async Task RunAsync(string connection, IServiceProvider provider, Action<bool, string> check)
    {
        await using var sql = new SqlConnection(connection);
        await sql.OpenAsync();
        await new SqlCommand("CREATE SCHEMA accounting", sql).ExecuteNonQueryAsync();
        await new SqlCommand("CREATE SCHEMA purchases", sql).ExecuteNonQueryAsync();
        await new SqlCommand("""
            CREATE TABLE accounting.JournalEntries(CompanyId int, Source nvarchar(40), SourceDocumentId nvarchar(50));
            CREATE TABLE purchases.PaymentsMade(Id int, Branch nvarchar(100));
            CREATE TABLE purchases.Bills(Id int, Branch nvarchar(100));
            INSERT purchases.PaymentsMade VALUES(1,'Allowed'),(2,'Other'),(3,'Allowed');
            INSERT purchases.Bills VALUES(1,'Allowed'),(2,'Other'),(3,'Allowed');
            INSERT accounting.JournalEntries VALUES(1,'PaymentMade','1'),(2,'PaymentMade','2'),(2,'PaymentMade','3'),
                (1,'PurchaseBill','1'),(2,'PurchaseBill','2'),(2,'PurchaseBill','3');
            """, sql).ExecuteNonQueryAsync();
        await using var database = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection).Options);
        foreach (var controllerType in new[] { typeof(PaymentMadeReversalsController), typeof(PurchaseBillReversalsController) })
        {
            foreach (var id in new[] { 1, 2, 3, 99 })
            {
                var http = new DefaultHttpContext();
                http.Items[typeof(FinanceInternalIdentity)] = new FinanceInternalIdentity("fixture-worker", [1]);
                var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
                var controller = RuntimeHelpers.GetUninitializedObject(controllerType);
                var argumentName = controllerType == typeof(PaymentMadeReversalsController) ? "paymentId" : "billId";
                var context = new ActionExecutingContext(action, [], new Dictionary<string, object?> { [argumentName] = id }, controller);
                var entered = false;
                await new InternalPostingCompanyFilter(database).OnActionExecutionAsync(context, () =>
                {
                    entered = true;
                    return Task.FromResult(new ActionExecutedContext(action, [], controller));
                });
                check(entered == (id == 1) && (entered || context.Result is StatusCodeResult { StatusCode: 403 }),
                    $"{controllerType.Name} validates source and original journal companies, fixture {id}");
            }
        }
        await using var banking = new BankContext(new DbContextOptionsBuilder<BankContext>().UseSqlServer(connection).Options);
        foreach (var id in new[] { 1, 2 })
        {
            using var serviceScope = provider.CreateScope();
            var http = new DefaultHttpContext { RequestServices = serviceScope.ServiceProvider };
            http.Request.Headers["X-Test-Identity"] = "reader";
            http.Request.Headers["X-Test-Page"] = "/sales/payments";
            http.Items[typeof(BankPageFilter)] = new BankScope(200, ["Allowed"]) { CompanyIds = [1] };
            var accessor = provider.GetRequiredService<IHttpContextAccessor>();
            accessor.HttpContext = http;
            try
            {
                // Null service intentionally fails if a rejected request reaches payment resolution.
                var controller = new PaymentSync(banking, null!) { ControllerContext = new ControllerContext { HttpContext = http } };
                var result = await controller.ResolveReceivedAsync(id, new ResolveDto(), default);
                check(id == 1 ? result is StatusCodeResult { StatusCode: 403 } : result is NotFoundResult,
                    "Payment maintenance rejects missing action grants and other-company receipts before resolution");
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }
    }
}
