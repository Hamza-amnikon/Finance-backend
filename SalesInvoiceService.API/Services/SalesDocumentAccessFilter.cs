using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.DTOs;
using SparkFinance.Database;
using SparkFinance.Http;

namespace SalesInvoiceService.API.Services
{
    public sealed class SalesDocumentAccessAttribute : TypeFilterAttribute
    {
        public SalesDocumentAccessAttribute(string route, string action = "view", string source = "invoice")
            : base(typeof(SalesDocumentAccessFilter))
        {
            Arguments = [route, action, source];
        }
    }

    public sealed class SalesDocumentAccessFilter(
        string route, string action, string source, SalesInvoiceDbContext database)
        : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var scope = await FinanceCompanyAccess.GetReadScopeAsync(http, route, http.RequestAborted);
            if (scope.Status != 200)
            {
                context.Result = new StatusCodeResult(scope.Status);
                return;
            }
            string? branch = null;
            object? Argument(string name) => context.ActionArguments.TryGetValue(name, out var value) ? value : null;
            if (source == "branch")
            {
                branch = Argument("branch") as string;
            }
            else if (source == "payment" && Argument("paymentId") is int paymentId)
            {
                branch = await database.SalesInvoicePayments.IgnoreQueryFilters().AsNoTracking()
                    .Where(payment => payment.Id == paymentId).Select(payment => payment.SalesInvoice.Branch)
                    .SingleOrDefaultAsync(http.RequestAborted);
            }
            else if (source == "estimate" && context.ActionArguments.Values.OfType<CreateInvoiceFromEstimateDto>().FirstOrDefault() is { } dto)
            {
                var quotation = await FinanceCompanyAccess.GetReadScopeAsync(http, "/sales/estimates", http.RequestAborted);
                if (quotation.Status != 200)
                {
                    context.Result = new StatusCodeResult(quotation.Status);
                    return;
                }
                branch = database.Database.IsFinanceMySql()
                    ? await database.Database.SqlQuery<string>($"SELECT Branch AS Value FROM sales__SalesEstimates WHERE Id = {dto.EstimateId}").SingleOrDefaultAsync(http.RequestAborted)
                    : await database.Database.SqlQuery<string>($"SELECT Branch AS Value FROM sales.SalesEstimates WHERE Id = {dto.EstimateId}").SingleOrDefaultAsync(http.RequestAborted);
                if (branch != null && !quotation.Allows(branch))
                {
                    branch = null;
                }
            }
            else if (Argument("salesInvoiceId") is int invoiceId)
            {
                branch = await database.SalesInvoices.AsNoTracking().Where(invoice => invoice.Id == invoiceId)
                    .Select(invoice => invoice.Branch).SingleOrDefaultAsync(http.RequestAborted);
            }
            if (branch == null || !scope.Allows(branch.Trim()))
            {
                context.Result = new NotFoundResult();
                return;
            }
            var permitted = action switch
            {
                "view" => true,
                "create" => scope.AllowsAction(branch.Trim(), scope.CreatableBranches),
                "void" => scope.AllowsAction(branch.Trim(), scope.VoidableBranches),
                _ => false
            };
            if (!permitted)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }
            await next();
        }
    }
}
