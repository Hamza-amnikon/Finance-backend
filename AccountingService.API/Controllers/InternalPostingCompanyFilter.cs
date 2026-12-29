using AccountingService.API.Data;
using AccountingService.API.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Database;
using SparkFinance.Http;

namespace AccountingService.API.Controllers
{
    public sealed class InternalPostingCompanyFilter(AccountingDbContext database) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            if (http.Items[typeof(FinanceInternalIdentity)] is not FinanceInternalIdentity identity)
            {
                context.Result = new StatusCodeResult(401);
                return;
            }
            var dto = context.ActionArguments.Values.FirstOrDefault(value => value?.GetType().Namespace == "AccountingService.API.DTOs");
            var branch = dto?.GetType().GetProperty("Branch")?.GetValue(dto) as string;
            var companyId = dto?.GetType().GetProperty("CompanyId")?.GetValue(dto) as int?;
            int? originalCompanyId = null;
            object? Argument(string name) => context.ActionArguments.TryGetValue(name, out var value) ? value : null;
            if (dto == null)
            {
                if (context.Controller is PaymentMadeReversalsController && Argument("paymentId") is int paymentId)
                {
                    var sourceId = paymentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    originalCompanyId = await database.JournalEntries.AsNoTracking()
                        .Where(row => row.Source == JournalEntrySource.PaymentMade && row.SourceDocumentId == sourceId)
                        .Select(row => (int?)row.CompanyId).SingleOrDefaultAsync(http.RequestAborted);
                    branch = database.Database.IsFinanceMySql()
                        ? await database.Database.SqlQuery<string>($"SELECT Branch AS Value FROM purchases__PaymentsMade WHERE Id = {paymentId}").SingleOrDefaultAsync(http.RequestAborted)
                        : await database.Database.SqlQuery<string>($"SELECT Branch AS Value FROM purchases.PaymentsMade WHERE Id = {paymentId}").SingleOrDefaultAsync(http.RequestAborted);
                }
                else if (context.Controller is PurchaseBillReversalsController && Argument("billId") is int billId)
                {
                    var sourceId = billId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    originalCompanyId = await database.JournalEntries.AsNoTracking()
                        .Where(row => row.Source == JournalEntrySource.PurchaseBill && row.SourceDocumentId == sourceId)
                        .Select(row => (int?)row.CompanyId).SingleOrDefaultAsync(http.RequestAborted);
                    branch = database.Database.IsFinanceMySql()
                        ? await database.Database.SqlQuery<string>($"SELECT Branch AS Value FROM purchases__Bills WHERE Id = {billId}").SingleOrDefaultAsync(http.RequestAborted)
                        : await database.Database.SqlQuery<string>($"SELECT Branch AS Value FROM purchases.Bills WHERE Id = {billId}").SingleOrDefaultAsync(http.RequestAborted);
                }
            }
            var companies = branch == null ? [] : await database.Set<LedgerBranchAccessLookup>().AsNoTracking()
                .Where(row => row.Name == branch).Select(row => row.AccountingCompanyId).ToArrayAsync(http.RequestAborted);
            if (companies.Length != 1 || !companies[0].HasValue ||
                !identity.CompanyIds.Contains(companies[0]!.Value) ||
                (companyId.HasValue && companyId != companies[0]) ||
                (originalCompanyId.HasValue && (originalCompanyId != companies[0] || !identity.CompanyIds.Contains(originalCompanyId.Value))))
            {
                context.Result = new StatusCodeResult(403);
                return;
            }
            await next();
        }
    }
}
