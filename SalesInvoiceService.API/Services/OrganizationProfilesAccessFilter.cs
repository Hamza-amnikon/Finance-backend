using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SparkFinance.Http;

namespace SalesInvoiceService.API.Services
{
    // Legacy profiles have no company owner. Do not guess ownership from names or currency.
    public sealed class OrganizationProfilesAccessFilter : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (!FinancePageAccessFilter.Scope(context.HttpContext).IsAdmin)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }
            await next();
        }
    }
}
