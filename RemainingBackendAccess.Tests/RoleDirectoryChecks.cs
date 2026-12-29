extern alias RoleApi;
extern alias PermissionApi;

using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoleContext = RoleApi::RoleService.API.Data.RoleDbContext;
using RoleFilter = RoleApi::RoleService.API.Authentication.RoleManagementPermissionFilter;
using RoleClient = PermissionApi::PermissionService.API.CallOtherApis.RoleServiceClient;

internal static class RoleDirectoryChecks
{
    public static async Task RunAsync(string connection, Action<bool, string> check)
    {
        await using var sql = new SqlConnection(connection);
        await sql.OpenAsync();
        await new SqlCommand("CREATE SCHEMA security", sql).ExecuteNonQueryAsync();
        await new SqlCommand("""
            CREATE TABLE security.Permissions(PermissionId int, PermissionCode nvarchar(100), Status nvarchar(20));
            INSERT security.Permissions VALUES(1,'settings.roles','Active'),(2,'settings.users','Active'),
                (3,'settings.role-permissions','Active'),(4,'settings.roles','Inactive'),(5,'sales.invoices','Active');
            CREATE TABLE security.RolePermissions(RoleId int, PermissionId int, CompanyId int, CanView bit, CanCreate bit, CanEdit bit, CanDelete bit);
            INSERT security.RolePermissions VALUES(1,1,1,1,0,0,0),(2,2,1,1,0,0,0),(3,3,1,1,0,0,0),
                (4,4,1,1,1,1,1),(5,5,1,1,1,1,1),(6,1,NULL,1,1,1,1),(7,1,1,0,1,1,1),(8,1,1,1,1,1,1);
            CREATE TABLE security.Roles(RoleId int, Role nvarchar(100));
            INSERT security.Roles VALUES(99,'Admin');
            """, sql).ExecuteNonQueryAsync();
        var options = new DbContextOptionsBuilder<RoleContext>().UseSqlServer(connection).Options;
        foreach (var scenario in new[]
        {
            (Role: 0, Method: "GET", Expected: 401),
            (Role: 1, Method: "GET", Expected: 200),
            (Role: 2, Method: "GET", Expected: 200),
            (Role: 3, Method: "GET", Expected: 200),
            (Role: 4, Method: "GET", Expected: 403),
            (Role: 5, Method: "GET", Expected: 403),
            (Role: 6, Method: "GET", Expected: 403),
            (Role: 7, Method: "GET", Expected: 403),
            (Role: 2, Method: "POST", Expected: 403),
            (Role: 1, Method: "POST", Expected: 403),
            (Role: 8, Method: "POST", Expected: 200),
            (Role: 8, Method: "DELETE", Expected: 403)
        })
        {
            await using var database = new RoleContext(options);
            var http = new DefaultHttpContext();
            http.Request.Method = scenario.Method;
            if (scenario.Role != 0)
            {
                http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("role_id", scenario.Role.ToString())], "Test"));
            }
            var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
            var arguments = new Dictionary<string, object?>();
            if (scenario.Method != "POST")
            {
                arguments["id"] = 99;
            }
            var context = new ActionExecutingContext(action, [], arguments, new object());
            var entered = false;
            await new RoleFilter(database).OnActionExecutionAsync(context, () =>
            {
                entered = true;
                return Task.FromResult(new ActionExecutedContext(action, [], new object()));
            });
            var actual = entered ? 200 : context.Result is UnauthorizedResult ? 401 : context.Result is ForbidResult ? 403 : 0;
            check(actual == scenario.Expected, $"Role directory {scenario.Method}, fixture role {scenario.Role}: {scenario.Expected}");
        }

        var incoming = new DefaultHttpContext();
        incoming.Request.Headers.Authorization = "Bearer fixture-token";
        incoming.Request.Headers.Cookie = "finance=fixture-session";
        incoming.Request.Headers["X-Finance-Authentication"] = "session";
        incoming.Request.Headers["X-Finance-Role"] = "Admin";
        incoming.Request.Headers["X-Finance-Service-Key"] = "forged";
        var recorder = new RoleRequestRecorder();
        using var client = new HttpClient(recorder) { BaseAddress = new Uri("https://roles.example.test/") };
        var response = await new RoleClient(client, new HttpContextAccessor { HttpContext = incoming }).GetByIdAsync(1, default);
        check(response?.RoleId == 1 && recorder.Path == "https://roles.example.test/api/role/1", "Role lookup uses its configured service");
        check(recorder.Headers.SetEquals(["Authorization", "Cookie", "X-Finance-Authentication"]), "Role lookup forwards session credentials without trusting supplied roles or worker keys");
    }

    private sealed class RoleRequestRecorder : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public HashSet<string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsoluteUri;
            Headers.UnionWith(request.Headers.Select(header => header.Key));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"roleId\":1,\"role\":\"Reader\",\"status\":\"Active\"}", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
