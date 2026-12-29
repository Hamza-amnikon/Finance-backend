using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace SparkFinance.Http
{
    public sealed class FinancePageAccessAttribute : TypeFilterAttribute
    {
        public FinancePageAccessAttribute(params string[] routes) : base(typeof(FinancePageAccessFilter))
        {
            Arguments = [routes];
            Order = -100;
        }
    }

    public sealed class FinanceSqlScope
    {
        public List<KeyValuePair<string, object>> Parameters { get; } = [];

        // Column names are application constants; grant values are always bound parameters.
        public string In(string column, IEnumerable<object>? values)
        {
            if (values == null)
            {
                return "1 = 1";
            }
            var names = new List<string>();
            foreach (var value in values)
            {
                var name = "@financeScope" + Parameters.Count;
                Parameters.Add(new(name, value));
                names.Add(name);
            }
            return names.Count == 0 ? "1 = 0" : column + " IN (" + string.Join(", ", names) + ")";
        }
    }

    public sealed class FinancePageAccessFilter(string[] routes, FinanceCompanyAccess access) : IAsyncActionFilter
    {
        public static FinanceCompanyScope Scope(HttpContext context)
        {
            return (FinanceCompanyScope)context.Items[typeof(FinancePageAccessFilter)]!;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var scopes = new List<FinanceCompanyScope>();
            foreach (var route in routes)
            {
                var scope = await access.GetAsync(http.Request, route, http.RequestAborted);
                if (scope.Status == 403)
                {
                    continue;
                }
                if (scope.Status != 200)
                {
                    context.Result = new StatusCodeResult(scope.Status);
                    return;
                }
                if (scope.IsAdmin || scope.CompanyIds is { Length: > 0 })
                {
                    scopes.Add(scope);
                }
            }
            if (scopes.Count == 0)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }
            var admin = scopes.FirstOrDefault(scope => scope.IsAdmin);
            http.Items[typeof(FinancePageAccessFilter)] = admin ?? (scopes.Count == 1 ? scopes[0] : new FinanceCompanyScope(
                200, scopes.SelectMany(scope => scope.Branches ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            {
                CompanyIds = scopes.SelectMany(scope => scope.CompanyIds ?? []).Distinct().ToArray(),
                ActorId = scopes.Select(scope => scope.ActorId).FirstOrDefault(actor => actor != null)
            });
            await next();
        }
    }
}
