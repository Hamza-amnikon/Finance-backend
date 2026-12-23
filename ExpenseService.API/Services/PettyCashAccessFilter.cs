using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Http;

namespace ExpenseService.API.Services
{
    public sealed class PettyCashAccessFilter(FinanceCompanyAccess access, ExpenseDbContext context) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext action, ActionExecutionDelegate next)
        {
            var http = action.HttpContext;
            var scope = await access.GetAsync(http.Request, "/expenses", http.RequestAborted);
            if (scope.Status != 200 || scope.CompanyIds is { Length: 0 })
            {
                action.Result = new StatusCodeResult(scope.Status == 200 ? 403 : scope.Status);
                return;
            }
            http.Items[typeof(PettyCashAccessFilter)] = scope;
            var companyId = action.ActionArguments.Values.OfType<PettyCashSpendingDto>().FirstOrDefault()?.CompanyId;
            if (action.ActionArguments.TryGetValue("companyId", out var company) && company is int selected)
            {
                companyId = selected;
            }
            if (action.ActionArguments.TryGetValue("id", out var id) && id is int spendingId)
            {
                companyId = await context.PettyCashSpendings.AsNoTracking().Where(row => row.Id == spendingId)
                    .Select(row => (int?)row.CompanyId).SingleOrDefaultAsync(http.RequestAborted);
                if (!companyId.HasValue)
                {
                    action.Result = new NotFoundResult();
                    return;
                }
            }
            if (companyId.HasValue && !scope.AllowsCompany(companyId.Value))
            {
                action.Result = new NotFoundResult();
                return;
            }
            if (http.Request.Method != "GET")
            {
                var name = action.ActionDescriptor.RouteValues["action"];
                var permissions = name == "Record" ? scope.CreatableCompanyIds : name == "Void" ? scope.VoidableCompanyIds : scope.EditableCompanyIds;
                if (string.IsNullOrWhiteSpace(scope.ActorId) || !companyId.HasValue || !scope.AllowsCompanyAction(companyId.Value, permissions))
                {
                    action.Result = new StatusCodeResult(403);
                    return;
                }
            }
            await next();
        }
    }
}
