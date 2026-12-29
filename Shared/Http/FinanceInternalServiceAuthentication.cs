using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;

namespace SparkFinance.Http
{
    public sealed record FinanceInternalIdentity(string ClientId, int[] CompanyIds);

    public sealed class FinanceInternalServiceAttribute : TypeFilterAttribute
    {
        public FinanceInternalServiceAttribute(string operation) : base(typeof(FinanceInternalServiceFilter))
        {
            Arguments = [operation];
        }
    }

    public sealed class FinanceInternalServiceFilter(string operation, IConfiguration configuration)
        : IAsyncAuthorizationFilter
    {
        public Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var client = http.Request.Headers["X-Finance-Service"];
            var supplied = http.Request.Headers["X-Finance-Service-Key"];
            if (client.Count != 1 || supplied.Count != 1 ||
                !Regex.IsMatch(client.ToString(), "^[A-Za-z0-9_.-]{1,80}$") || supplied.ToString().Length > 256)
            {
                context.Result = new StatusCodeResult(401);
                return Task.CompletedTask;
            }
            var settings = configuration.GetSection("InternalServiceAuthentication:Clients:" + client);
            var expected = settings["ApiKey"];
            if (string.IsNullOrEmpty(expected) || expected.Length < 32 ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied.ToString())))
            {
                context.Result = new StatusCodeResult(401);
                return Task.CompletedTask;
            }
            var operations = settings.GetSection("Operations").Get<string[]>() ?? [];
            var companies = settings.GetSection("CompanyIds").Get<int[]>() ?? [];
            if (!operations.Contains(operation, StringComparer.Ordinal) || companies.Length == 0 || companies.Any(id => id <= 0))
            {
                context.Result = new StatusCodeResult(403);
                return Task.CompletedTask;
            }
            http.Items[typeof(FinanceInternalIdentity)] = new FinanceInternalIdentity(client.ToString(), companies);
            return Task.CompletedTask;
        }
    }

    public sealed class FinanceInternalServiceHandler(IConfiguration configuration) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath.StartsWith("/api/accounting-postings/", StringComparison.Ordinal) == true)
            {
                var target = configuration["Services:AccountingPostingsService:BaseUrl"] ??
                    configuration["Services:AccountingPostingService:BaseUrl"] ?? configuration["Services:AccountingService:BaseUrl"];
                var identity = configuration["InternalServiceAuthentication:ClientId"];
                var key = configuration["InternalServiceAuthentication:ApiKey"];
                if (!Uri.TryCreate(target, UriKind.Absolute, out var allowed) ||
                    !string.IsNullOrEmpty(allowed.UserInfo) || !string.IsNullOrEmpty(request.RequestUri.UserInfo) ||
                    request.RequestUri.GetLeftPart(UriPartial.Authority) != allowed.GetLeftPart(UriPartial.Authority) ||
                    (allowed.Scheme != "https" && !(allowed.Scheme == "http" && allowed.IsLoopback)) ||
                    string.IsNullOrEmpty(identity) || string.IsNullOrEmpty(key) || key.Length < 32)
                {
                    throw new HttpRequestException("Internal accounting credentials or trusted destination are not configured.");
                }
                request.Headers.Remove("X-Finance-Service");
                request.Headers.Remove("X-Finance-Service-Key");
                request.Headers.Add("X-Finance-Service", identity);
                request.Headers.Add("X-Finance-Service-Key", key);
            }
            return base.SendAsync(request, cancellationToken);
        }
    }
}
