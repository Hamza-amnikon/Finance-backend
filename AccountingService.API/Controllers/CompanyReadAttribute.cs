using AccountingService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AccountingService.API.Controllers;

public sealed class CompanyReadAttribute : TypeFilterAttribute
{
    public CompanyReadAttribute(string permissionCode, bool requireCompany = true)
        : base(typeof(CompanyReadFilter))
    {
        Arguments = [permissionCode, requireCompany];
    }
}

public sealed class CompanyReadFilter(
    string permissionCode,
    bool requireCompany,
    IAccountingPageAccess companyAccess,
    ILogger<CompanyReadFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var access = await companyAccess.GetAsync(http.Request, permissionCode, http.RequestAborted);
            if (access.Status != 200)
            {
                context.Result = new StatusCodeResult(access.Status);
                return;
            }

            if (requireCompany)
            {
                var selectedCompany = http.Request.Query["companyId"];
                if (selectedCompany.Count != 1 ||
                    !int.TryParse(selectedCompany, out var companyId) || !access.Allows(companyId))
                {
                    context.Result = new StatusCodeResult(403);
                    return;
                }
            }
            else if (!access.IsAdmin && access.CompanyIds.Count == 0)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }

            http.Items[typeof(LedgerAccess)] = access;
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            context.Result = new StatusCodeResult(499);
            return;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Accounting report company access could not be verified.");
            context.Result = new StatusCodeResult(503);
            return;
        }

        await next();
    }
}
