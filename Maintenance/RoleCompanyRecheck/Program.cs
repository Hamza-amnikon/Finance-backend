using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AccountingService.API.Controllers;
using AccountingService.API.Data;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

// Read only: real permission/branch queries, isolated token/session substitutes.
// No real user session, worker, transaction endpoint, migration or SaveChanges is used.
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationIntent = ApplicationIntent.ReadOnly,
    ApplicationName = "FinanceReadOnlyRoleCompanyRecheck",
    ConnectTimeout = 10
};
if (connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected Finance database.");
}
var snapshot = JsonDocument.Parse(await File.ReadAllTextAsync("tmp/code-review/page-access-snapshot.json")).RootElement;
var roles = snapshot.GetProperty("roles").EnumerateArray().ToArray();
var catalog = snapshot.GetProperty("catalog").EnumerateArray().ToArray();
var grants = snapshot.GetProperty("grants").EnumerateArray().ToArray();
var options = new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection.ConnectionString).Options;
await using var database = new AccountingDbContext(options);
var testConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["GeneralLedgerAccess:AuthSessionUrl"] = "https://isolated-session.example.test/api/auth/session"
}).Build();
var fixtureUserId = Guid.NewGuid();
using var services = new ServiceCollection().AddSingleton<IAuthenticationService>(new VerifiedFixtureToken(fixtureUserId)).BuildServiceProvider();
var session = new FixtureSession(fixtureUserId);
using var client = new HttpClient(session);
var access = new GeneralLedgerAccess(client, testConfiguration, new FixtureEnvironment(), database);
var checks = 0;
void Check(bool value, string message)
{
    if (!value)
    {
        throw new InvalidOperationException("FAIL: " + message);
    }
    checks++;
}
foreach (var role in roles)
{
    session.RoleId = role.GetProperty("roleId").GetInt32();
    session.Role = role.GetProperty("role").GetString()!;
    session.IsAdmin = session.Role == "Admin";
    foreach (var page in catalog)
    {
        var code = page.GetProperty("permissionCode").GetString()!;
        var route = page.GetProperty("route").GetString()!;
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Headers.Authorization = "Bearer isolated-fixture-token";
        http.Request.Headers["X-Finance-Authentication"] = "microsoft";
        var actual = await access.GetAsync(http.Request, code, default);
        var expected = grants.Where(grant => grant.GetProperty("roleId").GetInt32() == session.RoleId &&
            grant.GetProperty("permissionId").GetInt32() == page.GetProperty("permissionId").GetInt32() &&
            grant.GetProperty("companyId").ValueKind == JsonValueKind.Number && grant.GetProperty("companyId").GetInt32() > 0 &&
            grant.GetProperty("canView").GetBoolean() && page.GetProperty("status").GetString() == "Active").ToArray();
        Check(actual.Status == 200 && actual.IsAdmin == session.IsAdmin, session.Role + " identity verification");
        foreach (var companyId in new[] { 1, 2, 999999 })
        {
            Check(actual.Allows(companyId) == (session.IsAdmin || expected.Any(grant => grant.GetProperty("companyId").GetInt32() == companyId)),
                $"{session.Role} {code} company {companyId}");
        }
        foreach (var property in typeof(LedgerAccess).GetProperties().Where(property => property.Name.EndsWith("CompanyIds") && property.Name != "CompanyIds"))
        {
            var action = property.Name switch
            {
                "CreatableCompanyIds" => "canCreate", "EditableCompanyIds" => "canEdit", "DeletableCompanyIds" => "canDelete",
                "ExportableCompanyIds" => "canExport", "CancellableCompanyIds" => "canCancel", "ApprovableCompanyIds" => "canApprove",
                "IssuableCompanyIds" => "canIssue", "PostableCompanyIds" => "canPost", "VoidableCompanyIds" => "canVoid",
                "ReversibleCompanyIds" => "canReverse", "ReconcilableCompanyIds" => "canReconcile", _ => throw new InvalidOperationException()
            };
            if (!session.IsAdmin)
            {
                var permitted = ((IReadOnlyList<int>)property.GetValue(actual)!).Order().ToArray();
                var expectedIds = expected.Where(grant => grant.GetProperty(action).GetBoolean()).Select(grant => grant.GetProperty("companyId").GetInt32()).Distinct().Order().ToArray();
                Check(permitted.SequenceEqual(expectedIds), session.Role + " " + code + " " + action);
            }
        }
        var controller = new CompanyAccessController(database, access, NullLogger<CompanyAccessController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        var response = await controller.Get(route, default);
        Check(response is OkObjectResult, session.Role + " " + route + " company lookup works");
        var data = JsonSerializer.SerializeToElement(((OkObjectResult)response).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(data.GetProperty("branches").EnumerateArray().All(branch => session.IsAdmin ||
            (branch.GetProperty("accountingCompanyId").ValueKind == JsonValueKind.Number && actual.Allows(branch.GetProperty("accountingCompanyId").GetInt32()))),
            session.Role + " branch choices contain only allowed companies");
        Check(http.Response.Headers.CacheControl == "no-store", "Company lookup cannot be cached");
    }
    Console.WriteLine("PASS: " + session.Role + " all " + catalog.Length + " saved page policies, company choices and action grants.");
}
await File.WriteAllTextAsync("tmp/code-review/role-company-recheck.json", JsonSerializer.Serialize(new
{
    checks, roles = roles.Length, pages = catalog.Length, liveWrites = false,
    coverage = "Real read-only grants and branch queries, isolated token/session verification; no real user sign-in"
}));
Console.WriteLine(checks + " read-only backend role/company checks passed.");

sealed class FixtureSession(Guid userId) : HttpMessageHandler
{
    public int RoleId { get; set; }
    public string Role { get; set; } = "";
    public bool IsAdmin { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri?.Host != "isolated-session.example.test")
        {
            throw new InvalidOperationException("Unexpected session request.");
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { UserId = userId, RoleId, Role, IsAdmin, Name = "Isolated policy check" })
        });
    }
}

sealed class VerifiedFixtureToken(Guid userId) : IAuthenticationService
{
    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId.ToString())], scheme));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, scheme!)));
    }
    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
}

sealed class FixtureEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Production;
    public string ApplicationName { get; set; } = "ReadOnlyRoleRecheck";
    public string ContentRootPath { get; set; } = "";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
