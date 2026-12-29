extern alias SalesApi;
extern alias ExpenseApi;
extern alias BankApi;

using System.Collections;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using AccountingService.API.Controllers;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SalesControllers = SalesApi::SalesInvoiceService.API.Controllers;
using AccountingService.API.Data;
using AccountingService.API.DTOs;
using SalesDbContext = SalesApi::SalesInvoiceService.API.Data.SalesInvoiceDbContext;
using SalesAccess = SalesApi::SparkFinance.Http.FinanceCompanyAccess;
using SalesDtos = SalesApi::SalesInvoiceService.API.DTOs;
using SalesServices = SalesApi::SalesInvoiceService.API.Services;
using BankControllers = BankApi::BankingService.API.Controllers;
using BankServices = BankApi::BankingService.API.Services;
using BankDtos = BankApi::BankingService.API.DTOs;
using BankAccess = BankApi::SparkFinance.Http.FinanceCompanyAccess;
using ExpenseControllers = ExpenseApi::ExpenseService.API.Controllers;
using ExpenseServices = ExpenseApi::ExpenseService.API.Services;
using ExpenseDbContext = ExpenseApi::ExpenseService.API.Data.ExpenseDbContext;
using ExpenseAccess = ExpenseApi::SparkFinance.Http.FinanceCompanyAccess;

// Regression checks only: no requests go to a live Finance API or database.
// Writes call inert mock services; database fixtures use a unique LocalDB database.
var database = "FinanceRemainingSecurity_" + Guid.NewGuid().ToString("N");
var connection = $"Server=(localdb)\\MSSQLLocalDB;Database={database};Trusted_Connection=True;TrustServerCertificate=True";
await using var master = new SqlConnection("Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
await master.OpenAsync();
var created = false;
var results = new List<object>();
var checks = 0;
void Check(bool passed, string name)
{
    if (!passed)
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
        await new SqlCommand("CREATE SCHEMA expenses", sql).ExecuteNonQueryAsync();
        await new SqlCommand("CREATE SCHEMA amnikon", sql).ExecuteNonQueryAsync();
        await new SqlCommand("CREATE SCHEMA sales", sql).ExecuteNonQueryAsync();
        await new SqlCommand("""
            CREATE TABLE amnikon.Branches(Id int, Name nvarchar(100), AccountingCompanyId int, IsActive bit);
            INSERT amnikon.Branches VALUES(1,'Allowed',1,1),(2,'Other',2,1);
            CREATE TABLE sales.SalesInvoices(Id int,Branch nvarchar(100));
            INSERT sales.SalesInvoices VALUES(1,'Allowed'),(2,'Other');
            CREATE TABLE sales.SalesInvoicePayments(Id int,SalesInvoiceId int,Status nvarchar(20));
            INSERT sales.SalesInvoicePayments VALUES(1,1,'Recorded'),(2,2,'Recorded');
            CREATE TABLE sales.SalesEstimates(Id int,Branch nvarchar(100));
            INSERT sales.SalesEstimates VALUES(1,'Allowed'),(2,'Other');
            """, sql).ExecuteNonQueryAsync();
        await new SqlCommand("""
            CREATE TABLE expenses.BankAccounts(Id int,CompanyId int,Name nvarchar(160),Currency nvarchar(3),LastFour nvarchar(4),CurrencyDecimalPlaces int);
            INSERT expenses.BankAccounts VALUES(1,1,'Permitted company account','INR','1111',2),(2,2,'Other company account','INR','2222',2);
            """, sql).ExecuteNonQueryAsync();
    }
    foreach (var provider in new[] { "SqlServer", "MySql" })
    {
        var serviceKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = provider,
            ["Services:AccountingService:BaseUrl"] = "https://scope.example.test/",
            ["InternalServiceAuthentication:Clients:test-worker:ApiKey"] = serviceKey,
            ["InternalServiceAuthentication:Clients:test-worker:Operations:0"] = "sales-invoices.post",
            ["InternalServiceAuthentication:Clients:test-worker:CompanyIds:0"] = "1"
        });
        builder.Services.AddSingleton<IAccountingPageAccess, DeniedAccountingAccess>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddDbContext<AccountingDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddDbContext<SalesDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddScoped<InternalPostingCompanyFilter>();
        builder.Services.AddScoped<SalesServices.OrganizationProfilesAccessFilter>();
        builder.Services.AddScoped<SalesServices.InvoiceTaxSettingsService>();
        builder.Services.AddScoped<SalesServices.ReceivedPaymentVoidService>();
        builder.Services.AddSingleton(services => new SalesAccess(new HttpClient(new PermittedCompanyOne(services.GetRequiredService<IHttpContextAccessor>())), builder.Configuration,
            NullLogger<SalesAccess>.Instance));
        builder.Services.AddSingleton(new ExpenseAccess(new HttpClient(new PermittedCompanyOne(new HttpContextAccessor())), builder.Configuration,
            NullLogger<ExpenseAccess>.Instance));
        builder.Services.AddSingleton(new BankAccess(new HttpClient(new PermittedCompanyOne(new HttpContextAccessor())), builder.Configuration,
            NullLogger<BankAccess>.Instance));
        builder.Services.AddDbContext<ExpenseDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddScoped<ExpenseServices.ExpenseAccessFilter>();
        builder.Services.AddSingleton(MockService.Create<ExpenseServices.IExpenseService>());
        builder.Services.AddSingleton(MockService.Create<ExpenseServices.IExpenseLookupService>());
        builder.Services.AddSingleton(MockService.Create<BankServices.IBankAccountService>());
        builder.Services.AddSingleton(MockService.Create<BankServices.IBankTransferService>(method =>
            method == "GetByIdAsync" ? Task.FromResult<BankDtos.BankTransferResponseDto?>(new()
            {
                Id = 1, SourceCompanyId = 1, DestinationCompanyId = 2,
                DestinationBankAccountName = "Other company's account"
            }) : null));
        var mocks = new List<MockService>();
        void Add<T>() where T : class
        {
            var service = MockService.Create<T>();
            mocks.Add((MockService)(object)service);
            builder.Services.AddSingleton(service);
        }
        Add<ISalesInvoicePostingService>();
        Add<ISalesCreditNotePostingService>();
        Add<IPurchaseBillPostingService>();
        Add<IPaymentReceivedPostingService>();
        Add<IPaymentMadePostingService>();
        Add<SalesServices.ISalesInvoicePaymentService>();
        Add<SalesServices.IInvoiceEstimateConversionService>();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(AccountingPostingsController).Assembly)
            .AddApplicationPart(typeof(SalesControllers.SalesInvoicePaymentsController).Assembly)
            .AddApplicationPart(typeof(ExpenseControllers.ExpensesController).Assembly)
            .AddApplicationPart(typeof(BankControllers.BankTransfersController).Assembly);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        var posts = new[]
        {
            (Path: "/api/accounting-postings/sales-invoices", Controller: typeof(AccountingPostingsController), Method: "PostSalesInvoice"),
            (Path: "/api/accounting-postings/sales-credit-notes", Controller: typeof(AccountingPostingsController), Method: "PostSalesCreditNote"),
            (Path: "/api/accounting-postings/purchase-bills", Controller: typeof(AccountingPostingsController), Method: "PostPurchaseBill"),
            (Path: "/api/accounting-postings/payments-received", Controller: typeof(AccountingPostingsController), Method: "PostPaymentReceived"),
            (Path: "/api/accounting-postings/payments-made", Controller: typeof(AccountingPostingsController), Method: "PostPaymentMade"),
            (Path: "/api/sales-invoices/1/payments", Controller: typeof(SalesControllers.SalesInvoicePaymentsController), Method: "Create"),
            (Path: "/api/sales-invoices/from-estimate", Controller: typeof(SalesControllers.SalesInvoiceConversionsController), Method: "Create")
        };
        async Task<HttpResponseMessage> Send(HttpMethod method, string path, string identity = "", string page = "", object? payload = null, Type? payloadType = null)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Add("X-Test-Identity", identity);
            request.Headers.Add("X-Test-Page", page);
            if (payloadType != null)
            {
                request.Content = JsonContent.Create(payload, payloadType);
            }
            return await client.SendAsync(request);
        }
        foreach (var post in posts)
        {
            var dto = post.Controller.GetMethod(post.Method)!.GetParameters()
                .Select(parameter => parameter.ParameterType).First(type => type.Namespace?.EndsWith(".DTOs") == true);
            var before = mocks.Sum(mock => mock.Calls);
            using var response = await Send(HttpMethod.Post, post.Path, payload: Payload(dto), payloadType: dto);
            Check((int)response.StatusCode == 401, provider + " anonymous POST rejected: " + post.Path);
            Check(mocks.Sum(mock => mock.Calls) == before, "Anonymous writes never reach a data service");
        }
        foreach (var path in new[] { "/api/expenses/bank-accounts?companyId=2", "/api/bank-transfers/1" })
        {
            using var response = await Send(HttpMethod.Get, path, "reader", path.Contains("expenses") ? "/expenses" : "/banking/transfers");
            var text = await response.Content.ReadAsStringAsync();
            Check(!response.IsSuccessStatusCode || (!text.Contains("\"companyId\":2") && !text.Contains("\"destinationCompanyId\":2")), provider + " other-company details blocked: " + path);
        }
        var invoiceDto = typeof(PostSalesInvoiceDto);
        foreach (var scenario in new[]
        {
            (Client: "test-worker", Key: "invalid", Path: "/api/accounting-postings/sales-invoices", Company: 1, Branch: "Allowed", Status: 401),
            (Client: "test-worker", Key: serviceKey, Path: "/api/accounting-postings/sales-invoices", Company: 1, Branch: "Allowed", Status: 200),
            (Client: "test-worker", Key: serviceKey, Path: "/api/accounting-postings/sales-invoices", Company: 2, Branch: "Other", Status: 403),
            (Client: "test-worker", Key: serviceKey, Path: "/api/accounting-postings/sales-invoices", Company: 1, Branch: "Other", Status: 403),
            (Client: "unknown-worker", Key: serviceKey, Path: "/api/accounting-postings/sales-invoices", Company: 1, Branch: "Allowed", Status: 401)
        })
        {
            var payload = Payload(invoiceDto)!;
            invoiceDto.GetProperty("CompanyId")!.SetValue(payload, scenario.Company);
            invoiceDto.GetProperty("Branch")!.SetValue(payload, scenario.Branch);
            using var request = new HttpRequestMessage(HttpMethod.Post, scenario.Path)
            {
                Content = JsonContent.Create(payload, invoiceDto)
            };
            request.Headers.Add("X-Finance-Service", scenario.Client);
            request.Headers.Add("X-Finance-Service-Key", scenario.Key);
            var before = mocks.Sum(mock => mock.Calls);
            using var response = await client.SendAsync(request);
            Check((int)response.StatusCode == scenario.Status, provider + " worker identity and company scope: " + scenario.Status);
            Check(scenario.Status == 200 || mocks.Sum(mock => mock.Calls) == before, "Rejected worker requests never reach posting");
        }
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounting-postings/sales-credit-notes")
        {
            Content = JsonContent.Create(Payload(typeof(PostSalesCreditNoteDto)), typeof(PostSalesCreditNoteDto))
        })
        {
            request.Headers.Add("X-Finance-Service", "test-worker");
            request.Headers.Add("X-Finance-Service-Key", serviceKey);
            using var response = await client.SendAsync(request);
            Check((int)response.StatusCode == 403, "A valid worker key cannot enter an ungranted operation");
        }
        var userCases = new[]
        {
            (Path: "/api/sales-invoices/1/payments", Page: "/sales/payments", Dto: typeof(SalesDtos.CreateSalesInvoicePaymentDto)),
            (Path: "/api/sales-invoices/from-estimate", Page: "/sales/invoices", Dto: typeof(SalesDtos.CreateInvoiceFromEstimateDto))
        };
        foreach (var item in userCases)
        {
            foreach (var identity in new[] { "none", "reader", "writer" })
            {
                using var response = await Send(HttpMethod.Post, item.Path, identity, item.Page, Payload(item.Dto), item.Dto);
                Check((int)response.StatusCode == (identity == "writer" ? 200 : 403), provider + " saved Create action enforced for " + identity);
            }
        }
        var reads = new[]
        {
            (Path: "/api/sales-invoices/2/payments", Page: "/sales/payments", Expected: 404),
            (Path: "/api/sales-invoices/1/payments", Page: "/sales/payments", Expected: 200),
            (Path: "/api/sales-invoices/tax-settings?branch=Other&invoiceDate=2026-01-01", Page: "/sales/invoices", Expected: 404),
            (Path: "/api/sales-invoices/tax-settings?branch=Allowed&invoiceDate=2026-01-01", Page: "unrelated", Expected: 403),
            (Path: "/api/organization-profiles", Page: "/settings/organization", Expected: 403)
        };
        foreach (var item in reads)
        {
            using var response = await Send(HttpMethod.Get, item.Path, "reader", item.Page);
            Check((int)response.StatusCode == item.Expected, provider + " scoped read: " + item.Path);
        }
        await SalesVoidFilterChecks.RunAsync(app.Services, Check);
        if (provider == "SqlServer")
        {
            await MaintenanceScopeChecks.RunAsync(connection, app.Services, Check);
        }
        await app.StopAsync();
    }
    Directory.CreateDirectory("tmp/code-review");
    await InternalServiceHandlerChecks.RunAsync(Check);
    await RoleDirectoryChecks.RunAsync(connection, Check);
    var json = JsonSerializer.Serialize(new { checks, fixtures = "LocalDB and inert services", liveWrites = false });
    await File.WriteAllTextAsync("tmp/code-review/remaining-access-fix-tests.json", json);
    Console.WriteLine(checks + " remaining-access HTTP checks passed. No live records or grants changed.");
}
finally
{
    if (created)
    {
        SqlConnection.ClearAllPools();
        await new SqlCommand($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]", master).ExecuteNonQueryAsync();
    }
}

static object? Payload(Type type)
{
    var underlying = Nullable.GetUnderlyingType(type);
    if (underlying != null)
    {
        return null;
    }
    if (type == typeof(string))
    {
        return "Test";
    }
    if (type == typeof(byte[]))
    {
        return new byte[8];
    }
    if (type == typeof(Guid))
    {
        return Guid.NewGuid();
    }
    if (type == typeof(DateOnly))
    {
        return new DateOnly(2026, 1, 1);
    }
    if (type == typeof(decimal))
    {
        return 1m;
    }
    if (type == typeof(int))
    {
        return 1;
    }
    if (type.IsEnum)
    {
        return Activator.CreateInstance(type);
    }
    if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
    {
        return Activator.CreateInstance(typeof(List<>).MakeGenericType(type.GetGenericArguments()[0]));
    }
    var value = Activator.CreateInstance(type);
    foreach (var property in type.GetProperties().Where(property => property.CanWrite))
    {
        var item = property.Name.Contains("Currency") ? "INR" :
            property.Name is "PaymentMode" or "PreferredPaymentMode" ? "Cash" : Payload(property.PropertyType);
        if (property.Name is "BankCurrency" or "BankAccountId" or "BankAmount")
        {
            item = null;
        }
        if (property.Name == "BankChargeAmount")
        {
            item = 0m;
        }
        if (property.PropertyType.IsGenericType && item is IList list &&
            property.GetCustomAttribute<System.ComponentModel.DataAnnotations.MinLengthAttribute>()?.Length > 0)
        {
            list.Add(Payload(property.PropertyType.GetGenericArguments()[0]));
        }
        property.SetValue(value, item);
    }
    return value;
}

public class MockService : DispatchProxy
{
    public int Calls { get; private set; }
    public Func<string, object?>? Response { get; set; }
    public static T Create<T>(Func<string, object?>? response = null) where T : class
    {
        var instance = DispatchProxy.Create<T, MockService>();
        ((MockService)(object)instance).Response = response;
        return instance;
    }
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Calls++;
        var response = Response?.Invoke(targetMethod!.Name);
        if (response != null)
        {
            return response;
        }
        var result = targetMethod!.ReturnType.GetGenericArguments().Single();
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result)
            .Invoke(null, [Activator.CreateInstance(result)]);
    }
}

public sealed class DeniedAccountingAccess : IAccountingPageAccess
{
    public Task<LedgerAccess> GetAsync(HttpRequest request, string? permissionCode, CancellationToken cancellationToken)
    {
        return Task.FromResult(new LedgerAccess(403, false, []));
    }
}

public sealed class PermittedCompanyOne(IHttpContextAccessor accessor) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var incoming = accessor.HttpContext!.Request;
        var identity = incoming.Headers["X-Test-Identity"].ToString();
        var page = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query)["route"].ToString();
        var matches = incoming.Headers["X-Test-Page"] == page ||
            (page == "/sales/estimates" && incoming.Headers["X-Test-Page"] == "/sales/invoices");
        var status = identity.Length == 0 ? 401 : 200;
        var allowed = identity is "reader" or "writer" or "voider" && matches;
        return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = JsonContent.Create(new
            {
                IsAdmin = false, ActorId = "isolated-viewer",
                CompanyIds = allowed ? new[] { 1 } : [],
                CreatableCompanyIds = identity == "writer" && allowed ? new[] { 1 } : [],
                VoidableCompanyIds = identity == "voider" && allowed ? new[] { 1 } : [],
                Branches = allowed ? new[] { new { Name = "Allowed", AccountingCompanyId = 1 } } : []
            })
        });
    }
}
