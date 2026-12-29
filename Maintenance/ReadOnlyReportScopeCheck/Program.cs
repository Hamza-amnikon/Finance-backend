extern alias SalesApi;
extern alias ExpenseApi;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AccountingService.API.Data;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SalesContext = SalesApi::SalesInvoiceService.API.Data.SalesInvoiceDbContext;
using ExpenseContext = ExpenseApi::ExpenseService.API.Data.ExpenseDbContext;
using SalesReport = SalesApi::SalesInvoiceService.API.Controllers.SalesReportsController;
using ExpenseReport = ExpenseApi::ExpenseService.API.Controllers.ExpenseReportsController;
using SalesAccess = SalesApi::SparkFinance.Http.FinanceCompanyAccess;
using ExpenseAccess = ExpenseApi::SparkFinance.Http.FinanceCompanyAccess;

// Explicitly read-only integration diagnostic. Only the two GET report controllers are loaded.
// No workers, mutations, migrations, real sessions or permission updates are registered.
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationIntent = ApplicationIntent.ReadOnly,
    ApplicationName = "FinanceReadOnlyReportScopeCheck",
    ConnectTimeout = 10
};
if (connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Select the existing Finance database for this read-only diagnostic.");
}
var branches = new List<ScopedBranch>();
var claims = new Dictionary<int, int>();
await using (var sql = new SqlConnection(connection.ConnectionString))
{
    await sql.OpenAsync();
    await using (var command = new SqlCommand("SELECT b.Name, b.AccountingCompanyId FROM amnikon.Branches b WHERE b.AccountingCompanyId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM amnikon.Branches other WHERE other.Name = b.Name AND other.Id <> b.Id)", sql))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            branches.Add(new ScopedBranch(reader.GetString(0), reader.GetInt32(1)));
        }
    }
    await using (var command = new SqlCommand("SELECT Id, CompanyId FROM expenses.ExpenseClaims", sql))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            claims[reader.GetInt32(0)] = reader.GetInt32(1);
        }
    }
}
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Services:AccountingService:BaseUrl"] = "https://isolated-scope.example.test/"
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddDbContext<SalesContext>(options => options.UseSqlServer(connection.ConnectionString));
builder.Services.AddDbContext<ExpenseContext>(options => options.UseSqlServer(connection.ConnectionString));
builder.Services.AddSingleton(services => new SalesAccess(new HttpClient(new ScopeHandler(services.GetRequiredService<IHttpContextAccessor>(), branches)),
    builder.Configuration, NullLogger<SalesAccess>.Instance));
builder.Services.AddSingleton(services => new ExpenseAccess(new HttpClient(new ScopeHandler(services.GetRequiredService<IHttpContextAccessor>(), branches)),
    builder.Configuration, NullLogger<ExpenseAccess>.Instance));
builder.Services.AddControllers().AddApplicationPart(typeof(SalesReport).Assembly).AddApplicationPart(typeof(ExpenseReport).Assembly)
    .ConfigureApplicationPartManager(parts => parts.FeatureProviders.Add(new ReportsOnly()));
await using var app = builder.Build();
app.MapControllers();
await app.StartAsync();
using var client = new HttpClient(new GetOnlyHandler { InnerHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false } })
{
    BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
};
var checks = 0;
void Check(bool condition, string text)
{
    if (!condition)
    {
        throw new Exception("FAIL: " + text);
    }
    checks++;
    Console.WriteLine("PASS: " + text);
}
async Task<JsonElement> Read(string kind, string identity, string page, int expected = 200)
{
    using var request = new HttpRequestMessage(HttpMethod.Get,
        $"/api/{kind}-reports?fromDate=2026-01-01&toDate={DateTime.Today:yyyy-MM-dd}");
    request.Headers.Add("X-Test-Identity", identity);
    request.Headers.Add("X-Test-Page", page);
    using var response = await client.SendAsync(request);
    Check((int)response.StatusCode == expected, kind + " report " + identity + " returns " + expected);
    if (expected != 200)
    {
        return default;
    }
    var body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode)
    {
        throw new Exception("Report returned an unexpected error.");
    }
    Check(response.Headers.CacheControl?.NoStore == true, "Report reads are not cached");
    return JsonSerializer.Deserialize<JsonElement>(body);
}
foreach (var kind in new[] { "sales", "expense" })
{
    var page = kind == "sales" ? "/reports/sales" : "/reports/expenses";
    await Read(kind, "", page, 401);
    await Read(kind, "none", page, 403);
    await Read(kind, "1", "unrelated.page", 403);
    var admin = await Read(kind, "admin", page);
    var field = kind == "sales" ? "documents" : "rows";
    var all = admin.GetProperty(field).EnumerateArray().ToArray();
    foreach (var role in ReadOnlyRoleScopes.Snapshot.GetProperty("roles").EnumerateArray())
    {
        var roleId = role.GetProperty("roleId").GetInt32();
        var isAdmin = role.GetProperty("role").GetString() == "Admin";
        var companyIds = ReadOnlyRoleScopes.Companies(roleId, page);
        var report = await Read(kind, "role:" + roleId, page, isAdmin || companyIds.Length > 0 ? 200 : 403);
        if (!isAdmin && companyIds.Length == 0)
        {
            continue;
        }
        var allowedBranches = branches.Where(branch => companyIds.Contains(branch.CompanyId)).Select(branch => branch.Name).ToHashSet();
        bool Allowed(JsonElement row)
        {
            if (isAdmin)
            {
                return true;
            }
            var type = row.GetProperty("type").GetString();
            if (kind == "expense" && type == "Expense")
            {
                return companyIds.Any(company => row.GetProperty("partyKey").GetString()!.StartsWith("expense:" + company + ":", StringComparison.Ordinal));
            }
            if (kind == "expense" && type is "Claim" or "ClaimPayment")
            {
                return companyIds.Contains(claims.GetValueOrDefault(row.GetProperty("id").GetInt32()));
            }
            return allowedBranches.Contains(row.GetProperty("branch").GetString()!);
        }
        var expectedRows = all.Where(Allowed).Select(row => row.GetRawText()).Order().ToArray();
        var actualRows = report.GetProperty(field).EnumerateArray().Select(row => row.GetRawText()).Order().ToArray();
        Check(actualRows.SequenceEqual(expectedRows), role.GetProperty("role").GetString() + " report preserves exactly its authorized rows and amounts");
        if (kind == "sales")
        {
            var expectedReceipts = admin.GetProperty("receipts").EnumerateArray()
                .Where(row => isAdmin || allowedBranches.Contains(row.GetProperty("branch").GetString()!))
                .Select(row => row.GetRawText()).Order().ToArray();
            var actualReceipts = report.GetProperty("receipts").EnumerateArray().Select(row => row.GetRawText()).Order().ToArray();
            Check(actualReceipts.SequenceEqual(expectedReceipts), "Role-scoped receipts preserve authorized amounts");
        }
    }
    foreach (var companyId in branches.Select(branch => branch.CompanyId).Distinct())
    {
        var report = await Read(kind, companyId.ToString(), page);
        var allowed = branches.Where(branch => branch.CompanyId == companyId).Select(branch => branch.Name).ToHashSet();
        bool Belongs(JsonElement row)
        {
            var type = row.GetProperty("type").GetString();
            if (kind == "expense" && type == "Expense")
            {
                return row.GetProperty("partyKey").GetString()!.StartsWith("expense:" + companyId + ":", StringComparison.Ordinal);
            }
            if (kind == "expense" && type is "Claim" or "ClaimPayment")
            {
                return claims.GetValueOrDefault(row.GetProperty("id").GetInt32()) == companyId;
            }
            return allowed.Contains(row.GetProperty("branch").GetString()!);
        }
        var scoped = report.GetProperty(field).EnumerateArray().ToArray();
        Check(scoped.All(Belongs), kind + " report contains only the permitted company's records");
        var expected = all.Where(Belongs).OrderBy(row => row.GetRawText()).Select(row => row.GetRawText()).ToArray();
        var actual = scoped.OrderBy(row => row.GetRawText()).Select(row => row.GetRawText()).ToArray();
        Check(expected.SequenceEqual(actual), kind + " report preserves every authorized row and its original amounts");
        if (kind == "sales")
        {
            Check(report.GetProperty("receipts").EnumerateArray().All(row => allowed.Contains(row.GetProperty("branch").GetString()!)),
                "Sales receipts remain within permitted branches");
        }
    }
}
await app.StopAsync();
await File.WriteAllTextAsync("tmp/code-review/read-only-report-scope-checks.json", JsonSerializer.Serialize(new { checks, liveWrites = false }));
Console.WriteLine($"{checks} read-only report scope checks passed; no financial records or grants changed.");

public sealed record ScopedBranch(string Name, int CompanyId);

public sealed class ReportsOnly : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
    {
        foreach (var controller in feature.Controllers.Where(type => type.AsType() != typeof(SalesReport) && type.AsType() != typeof(ExpenseReport)).ToArray())
        {
            feature.Controllers.Remove(controller);
        }
    }
}

public sealed class GetOnlyHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get)
        {
            throw new InvalidOperationException("This diagnostic permits GET requests only.");
        }
        return base.SendAsync(request, cancellationToken);
    }
}

public sealed class ScopeHandler(IHttpContextAccessor accessor, List<ScopedBranch> branches) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var incoming = accessor.HttpContext!.Request;
        var identity = incoming.Headers["X-Test-Identity"].ToString();
        var page = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query)["route"].ToString();
        var companyId = int.TryParse(identity, out var id) && incoming.Headers["X-Test-Page"] == page ? id : 0;
        var roleId = identity.StartsWith("role:") && int.TryParse(identity[5..], out var selectedRole) ? selectedRole : 0;
        var isAdmin = identity == "admin" || ReadOnlyRoleScopes.Snapshot.GetProperty("roles").EnumerateArray()
            .Any(role => role.GetProperty("roleId").GetInt32() == roleId && role.GetProperty("role").GetString() == "Admin");
        var companyIds = roleId > 0 && incoming.Headers["X-Test-Page"] == page ? ReadOnlyRoleScopes.Companies(roleId, page) :
            companyId > 0 ? new[] { companyId } : [];
        return Task.FromResult(new HttpResponseMessage(identity.Length == 0 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                IsAdmin = isAdmin, ActorId = "isolated-read-only-verification",
                CompanyIds = companyIds,
                Branches = branches.Where(branch => companyIds.Contains(branch.CompanyId)).Select(branch =>
                    new { branch.Name, AccountingCompanyId = branch.CompanyId }).ToArray()
            })
        });
    }
}

public static class ReadOnlyRoleScopes
{
    public static JsonElement Snapshot { get; } = JsonDocument.Parse(File.ReadAllText("tmp/code-review/page-access-snapshot.json")).RootElement;

    public static int[] Companies(int roleId, string route)
    {
        return Snapshot.GetProperty("permissions").GetProperty(roleId.ToString()).EnumerateArray()
            .Where(permission => permission.GetProperty("route").GetString() == route && permission.GetProperty("canView").GetBoolean())
            .Select(permission => permission.GetProperty("companyId").GetInt32()).Distinct().ToArray();
    }
}
