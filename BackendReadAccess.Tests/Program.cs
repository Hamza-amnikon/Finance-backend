extern alias SalesApi;
extern alias VendorApi;

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using AccountingService.API.Controllers;
using AccountingService.API.Data;
using AccountingService.API.DTOs;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SalesAccess = SalesApi::SparkFinance.Http.FinanceCompanyAccess;
using SalesControllers = SalesApi::SalesInvoiceService.API.Controllers;
using SalesDtos = SalesApi::SalesInvoiceService.API.DTOs;
using SalesServices = SalesApi::SalesInvoiceService.API.Services;
using VendorAccess = VendorApi::SparkFinance.Http.FinanceCompanyAccess;
using VendorController = VendorApi::VendorService.API.Controllers.VendorsController;
using VendorDtos = VendorApi::VendorService.API.DTOs;
using VendorServices = VendorApi::VendorService.API.Services;

// Fixtures and writes belong only to this disposable database, never SparkFinance.
var database = "FinanceReadAccess_" + Guid.NewGuid().ToString("N");
var connection = $"Server=(localdb)\\MSSQLLocalDB;Database={database};Trusted_Connection=True;TrustServerCertificate=True";
await using var master = new SqlConnection("Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
await master.OpenAsync();
var created = false;
var checks = 0;
void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new Exception("FAIL: " + name);
    }
    checks++;
    Console.WriteLine("PASS: " + name);
}
try
{
    await new SqlCommand($"CREATE DATABASE [{database}]", master).ExecuteNonQueryAsync();
    created = true;
    await using (var sql = new SqlConnection(connection))
    {
        await sql.OpenAsync();
        await new SqlCommand("""
            CREATE SCHEMA amnikon;
            """, sql).ExecuteNonQueryAsync();
        await new SqlCommand("CREATE SCHEMA sales", sql).ExecuteNonQueryAsync();
        await new SqlCommand("CREATE SCHEMA purchases", sql).ExecuteNonQueryAsync();
        await new SqlCommand("""
            CREATE TABLE amnikon.Branches(Id int,Name nvarchar(100),IsActive bit,AccountingCompanyId int);
            INSERT amnikon.Branches VALUES(1,'Allowed',1,1),(2,'Other',1,2),(3,'Duplicate',1,1),(4,'Duplicate',1,2),(5,'Quoted '' branch',1,1);
            CREATE TABLE sales.SalesInvoices(Id int,InvoiceNumber nvarchar(50),ClientId uniqueidentifier,ClientName nvarchar(200),Branch nvarchar(100),Currency nvarchar(3),InvoiceDate date,DueDate date,GrandTotal decimal(18,2),Status nvarchar(20));
            INSERT sales.SalesInvoices VALUES
                (1,'INV-1',NEWID(),'Allowed client','Allowed','INR','2026-01-01','2026-02-01',100,'Issued'),
                (2,'INV-2',NEWID(),'Other client','Other','INR','2026-01-01','2026-02-01',200,'Issued'),
                (3,'INV-3',NEWID(),'Unmapped client','Unmapped','INR','2026-01-01','2026-02-01',300,'Issued'),
                (4,'INV-4',NEWID(),'Ambiguous client','Duplicate','INR','2026-01-01','2026-02-01',400,'Issued'),
                (5,'INV-5',NEWID(),'Quoted client','Quoted '' branch','INR','2026-01-01','2026-02-01',500,'Issued');
            CREATE TABLE sales.SalesInvoicePayments(SalesInvoiceId int,Amount decimal(18,2),PaymentDate date,Status nvarchar(20));
            INSERT sales.SalesInvoicePayments VALUES(1,10,'2026-01-02','Recorded'),(1,80,'2026-01-02','Voided');
            CREATE TABLE sales.SalesCreditNotes(SalesInvoiceId int,GrandTotal decimal(18,2),CreditNoteDate date,Status nvarchar(20));
            INSERT sales.SalesCreditNotes VALUES(1,5,'2026-01-02','Issued');
            CREATE TABLE sales.CustomerCreditApplications(TargetInvoiceId int,Amount decimal(18,2),AppliedAtUtc datetime2);
            INSERT sales.CustomerCreditApplications VALUES(1,2,'2026-01-02');
            CREATE TABLE purchases.Bills(Id int,BillNumber nvarchar(50),VendorId uniqueidentifier,VendorName nvarchar(200),Branch nvarchar(100),Currency nvarchar(3),BillDate date,DueDate date,GrandTotal decimal(18,2),Status nvarchar(20));
            INSERT purchases.Bills VALUES(1,'BILL-1',NEWID(),'Allowed vendor','Allowed','INR','2026-01-01','2026-02-01',100,'Issued'),(2,'BILL-2',NEWID(),'Other vendor','Other','INR','2026-01-01','2026-02-01',200,'Issued');
            CREATE TABLE purchases.PaymentsMade(BillId int,Amount decimal(18,2),PaymentDate date,Status nvarchar(20));
            CREATE TABLE purchases.VendorCreditApplications(BillId int,Amount decimal(18,2),Status nvarchar(20),ApplicationDate date);
            """, sql).ExecuteNonQueryAsync();
    }

    foreach (var provider in new[] { "SqlServer", "MySql" })
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = provider,
            ["Services:AccountingService:BaseUrl"] = "https://scope.example.test/"
        });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddDbContext<AccountingDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddSingleton<IAccountingPageAccess, ReviewAccountingAccess>();
        builder.Services.AddSingleton(services => new SalesAccess(
            new HttpClient(new ReviewScopeHandler(services.GetRequiredService<IHttpContextAccessor>())),
            builder.Configuration, NullLogger<SalesAccess>.Instance));
        builder.Services.AddSingleton(services => new VendorAccess(
            new HttpClient(new ReviewScopeHandler(services.GetRequiredService<IHttpContextAccessor>())),
            builder.Configuration, NullLogger<VendorAccess>.Instance));

        var vendors = FixtureProxy.Create<VendorServices.IVendorService>((method, args) =>
        {
            var rows = new List<VendorDtos.VendorResponseDto>
            {
                new() { Id = ReviewScopeHandler.AllowedVendor, Branch = "Allowed" },
                new() { Id = ReviewScopeHandler.OtherVendor, Branch = "Other" }
            };
            if (method == "GetByIdAsync")
            {
                return Task.FromResult(rows.Find(row => row.Id == (Guid)args[0]!));
            }
            var branches = (string[]?)args[^1];
            rows = rows.Where(row => branches == null || branches.Contains(row.Branch)).ToList();
            return Task.FromResult((rows, rows.Count));
        });
        var payments = FixtureProxy.Create<SalesServices.ISalesInvoicePaymentService>((_, args) =>
        {
            var branches = (string[]?)args[^1];
            var rows = new List<SalesDtos.SalesInvoicePaymentResponseDto>
            {
                new() { Branch = "Allowed", Amount = 10 },
                new() { Branch = "Other", Amount = 20 }
            }.Where(row => branches == null || branches.Contains(row.Branch)).ToList();
            return Task.FromResult((rows, rows.Count));
        });
        var statements = FixtureProxy.Create<SalesServices.ICustomerStatementService>((method, args) =>
        {
            if (method == "GetAsync")
            {
                return Task.FromResult(new SalesDtos.CustomerStatementDto { Branch = (string)args[1]! });
            }
            var branches = (string[]?)args[^1];
            return Task.FromResult(new List<SalesDtos.CustomerStatementClientDto>
            {
                new() { Branch = "Allowed" }, new() { Branch = "Other" }
            }.Where(row => branches == null || branches.Contains(row.Branch)).ToList());
        });
        var financial = FixtureProxy.Create<IFinancialReportService>((_, args) =>
            Task.FromResult(new FinancialReportDto { CompanyId = (int)args[0]! }));
        var trial = FixtureProxy.Create<ITrialBalanceService>((_, args) =>
            Task.FromResult(new TrialBalanceResultDto { CompanyId = ((TrialBalanceQueryDto)args[0]!).CompanyId }));
        var reconciliation = FixtureProxy.Create<IReconciliationReportService>((_, args) =>
            Task.FromResult(new ReconciliationReportDto { CompanyId = (int)args[0]! }));
        builder.Services.AddSingleton(vendors);
        builder.Services.AddSingleton(payments);
        builder.Services.AddSingleton(statements);
        builder.Services.AddSingleton(financial);
        builder.Services.AddSingleton(trial);
        builder.Services.AddSingleton(reconciliation);
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(AgingReportsController).Assembly)
            .AddApplicationPart(typeof(SalesControllers.SalesPaymentsController).Assembly)
            .AddApplicationPart(typeof(VendorController).Assembly);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        var endpoints = new[]
        {
            (Path: "/api/vendors?page=1&pageSize=1", Page: "/purchases/vendors"),
            (Path: "/api/sales-invoices/payments?page=1&pageSize=1", Page: "/sales/payments"),
            (Path: "/api/customer-statements/clients", Page: "/sales/customer-statements"),
            (Path: "/api/financial-reports?companyId=1&fromDate=2026-01-01&toDate=2026-02-01", Page: "reports.financial"),
            (Path: "/api/trial-balance?companyId=1", Page: "accounting.trial-balance"),
            (Path: "/api/aging-reports?asOf=2026-02-01", Page: "reports.aging"),
            (Path: "/api/reconciliation-reports?companyId=1&asOf=2026-02-01", Page: "reports.reconciliation")
        };
        int Calls() => new object[] { vendors, payments, statements, financial, trial, reconciliation }
            .Sum(service => ((FixtureProxy)service).Calls);
        async Task<JsonElement> Read(string path, string page, string identity, int expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (identity.Length > 0)
            {
                request.Headers.Add("X-Test-Identity", identity);
            }
            request.Headers.Add("X-Test-Page", page);
            var before = Calls();
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Check((int)response.StatusCode == expected,
                $"{provider} {identity.DefaultIfEmpty('-').Aggregate("", (text, letter) => text + letter)} {path}: expected {expected}, got {(int)response.StatusCode} {((int)response.StatusCode >= 500 ? body : "")}");
            if (expected != 200)
            {
                if (expected != 404)
                {
                    Check(Calls() == before, "Denied request never reaches a data service");
                }
                return default;
            }
            Check(response.Headers.CacheControl?.NoStore == true, "Protected reads cannot be cached");
            return JsonSerializer.Deserialize<JsonElement>(body);
        }

        foreach (var endpoint in endpoints)
        {
            await Read(endpoint.Path, endpoint.Page, "", 401);
            await Read(endpoint.Path, endpoint.Page, "expired", 401);
            await Read(endpoint.Path, endpoint.Page, "forbidden", 403);
            await Read(endpoint.Path, endpoint.Page, "none", 403);
            await Read(endpoint.Path, endpoint.Page, "unavailable", 503);
            await Read(endpoint.Path, "unrelated.page", "reader", 403);
            await Read(endpoint.Path, endpoint.Page, "reader", 200);
            await Read(endpoint.Path, endpoint.Page, "admin", 200);
        }
        foreach (var endpoint in endpoints.Where(endpoint => endpoint.Path.Contains("companyId=")))
        {
            await Read(endpoint.Path.Replace("companyId=1", "companyId=2"), endpoint.Page, "reader", 403);
            await Read(endpoint.Path.Replace("companyId=1", "companyId=1&companyId=2"), endpoint.Page, "reader", 403);
            await Read(endpoint.Path.Replace("companyId=1", "companyId=2"), endpoint.Page, "admin", 200);
        }
        var vendorRows = await Read(endpoints[0].Path, endpoints[0].Page, "reader", 200);
        Check(vendorRows.GetProperty("total").GetInt32() == 1 &&
            vendorRows.GetProperty("data")[0].GetProperty("branch").GetString() == "Allowed", "Vendor list and count use only allowed branches");
        await Read("/api/vendors/" + ReviewScopeHandler.OtherVendor, endpoints[0].Page, "reader", 404);
        await Read("/api/vendors/" + ReviewScopeHandler.AllowedVendor, endpoints[0].Page, "reader", 200);
        var paymentRows = await Read(endpoints[1].Path, endpoints[1].Page, "reader", 200);
        Check(paymentRows.GetProperty("total").GetInt32() == 1, "Payment list receives the allowed company branches");
        await Read(endpoints[1].Path + "&branch=Other", endpoints[1].Page, "reader", 403);
        var statementRows = await Read(endpoints[2].Path, endpoints[2].Page, "reader", 200);
        Check(statementRows.GetArrayLength() == 1 && statementRows[0].GetProperty("branch").GetString() == "Allowed", "Statement choices contain only the allowed company");
        await Read("/api/customer-statements?clientId=" + Guid.NewGuid() + "&branch=Other&currency=INR", endpoints[2].Page, "reader", 403);
        var aging = await Read(endpoints[5].Path, endpoints[5].Page, "reader", 200);
        var agingRows = aging.GetProperty("rows").EnumerateArray().ToArray();
        Check(agingRows.Length == 3 && agingRows.All(row => new[] { "Allowed", "Quoted ' branch" }.Contains(row.GetProperty("branch").GetString())),
            "Aging filters both invoices and bills, unmapped branches and ambiguous company mappings");
        Check(agingRows.Single(row => row.GetProperty("number").GetString() == "INV-1").GetProperty("balance").GetDecimal() == 83,
            "Allowed aging balances retain payments, issued credits and credit applications");
        var adminAging = await Read(endpoints[5].Path, endpoints[5].Page, "admin", 200);
        Check(adminAging.GetProperty("rows").GetArrayLength() == 7, "Verified admin retains all aging data");
        var emptyAging = await Read(endpoints[5].Path, endpoints[5].Page, "unmapped", 200);
        Check(emptyAging.GetProperty("rows").GetArrayLength() == 0, "A permitted company without mapped branches gets no other-company aging rows");
        await app.StopAsync();
    }
    Console.WriteLine($"{checks} backend read-access checks passed. No live Finance records or permissions changed.");
}
finally
{
    if (created)
    {
        SqlConnection.ClearAllPools();
        await new SqlCommand($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]", master).ExecuteNonQueryAsync();
    }
}

public class FixtureProxy : DispatchProxy
{
    public int Calls { get; private set; }
    public Func<string, object?[], object?> Respond { get; set; } = null!;
    public static T Create<T>(Func<string, object?[], object?> respond) where T : class
    {
        var service = DispatchProxy.Create<T, FixtureProxy>();
        ((FixtureProxy)(object)service).Respond = respond;
        return service;
    }
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Calls++;
        return Respond(targetMethod!.Name, args!);
    }
}

public sealed class ReviewAccountingAccess : IAccountingPageAccess
{
    public Task<LedgerAccess> GetAsync(HttpRequest request, string? permissionCode, CancellationToken cancellationToken)
    {
        var identity = request.Headers["X-Test-Identity"].ToString();
        var status = ReviewScopeHandler.Status(identity);
        var matches = request.Headers["X-Test-Page"] == permissionCode;
        return Task.FromResult(new LedgerAccess(status, identity == "admin",
            identity == "reader" && matches ? [1] : identity == "unmapped" ? [99] : []));
    }
}

public sealed class ReviewScopeHandler(IHttpContextAccessor accessor) : HttpMessageHandler
{
    public static Guid AllowedVendor { get; } = Guid.NewGuid();
    public static Guid OtherVendor { get; } = Guid.NewGuid();
    public static int Status(string identity) => identity switch
    {
        "" or "expired" => 401,
        "forbidden" => 403,
        "unavailable" => 503,
        _ => 200
    };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var incoming = accessor.HttpContext!.Request;
        var identity = incoming.Headers["X-Test-Identity"].ToString();
        var page = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query)["route"];
        var allowed = identity == "reader" && incoming.Headers["X-Test-Page"] == page;
        return Task.FromResult(new HttpResponseMessage((HttpStatusCode)Status(identity))
        {
            Content = JsonContent.Create(new
            {
                IsAdmin = identity == "admin",
                CompanyIds = allowed ? new[] { 1 } : Array.Empty<int>(),
                Branches = allowed ? new[] { new { Name = "Allowed", AccountingCompanyId = 1 } } : [],
                ActorId = "isolated-test"
            })
        });
    }
}
