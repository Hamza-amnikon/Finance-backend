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
using SalesServices = SalesApi::SalesInvoiceService.API.Services;
using BankControllers = BankApi::BankingService.API.Controllers;
using BankServices = BankApi::BankingService.API.Services;
using BankDtos = BankApi::BankingService.API.DTOs;
using BankAccess = BankApi::SparkFinance.Http.FinanceCompanyAccess;
using ExpenseControllers = ExpenseApi::ExpenseService.API.Controllers;
using ExpenseServices = ExpenseApi::ExpenseService.API.Services;
using ExpenseDbContext = ExpenseApi::ExpenseService.API.Data.ExpenseDbContext;
using ExpenseAccess = ExpenseApi::SparkFinance.Http.FinanceCompanyAccess;

// Diagnostic repro only: no requests go to a live Finance API or database.
// Writes call inert mock services; database fixtures use a unique LocalDB database.
var database = "FinanceRemainingAccess_" + Guid.NewGuid().ToString("N");
var connection = $"Server=(localdb)\\MSSQLLocalDB;Database={database};Trusted_Connection=True;TrustServerCertificate=True";
await using var master = new SqlConnection("Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
await master.OpenAsync();
var created = false;
var results = new List<object>();
try
{
    await new SqlCommand($"CREATE DATABASE [{database}]", master).ExecuteNonQueryAsync();
    created = true;
    await using (var sql = new SqlConnection(connection))
    {
        await sql.OpenAsync();
        await new SqlCommand("CREATE SCHEMA expenses", sql).ExecuteNonQueryAsync();
        await new SqlCommand("""
            CREATE TABLE expenses.BankAccounts(Id int,CompanyId int,Name nvarchar(160),Currency nvarchar(3),LastFour nvarchar(4),CurrencyDecimalPlaces int);
            INSERT expenses.BankAccounts VALUES(1,1,'Permitted company account','INR','1111',2),(2,2,'Other company account','INR','2222',2);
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
        builder.Services.AddSingleton<IAccountingPageAccess, DeniedAccountingAccess>();
        builder.Services.AddSingleton(new ExpenseAccess(new HttpClient(new PermittedCompanyOne()), builder.Configuration,
            NullLogger<ExpenseAccess>.Instance));
        builder.Services.AddSingleton(new BankAccess(new HttpClient(new PermittedCompanyOne()), builder.Configuration,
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
        foreach (var post in posts)
        {
            var dto = post.Controller.GetMethod(post.Method)!.GetParameters()
                .Select(parameter => parameter.ParameterType).First(type => type.Namespace?.EndsWith(".DTOs") == true);
            var before = mocks.Sum(mock => mock.Calls);
            using var response = await client.PostAsync(post.Path, JsonContent.Create(Payload(dto), dto));
            results.Add(new
            {
                ProviderConfiguration = provider, DatabaseEngine = "SqlServer LocalDB fixtures",
                Verb = "POST", post.Path, Status = (int)response.StatusCode,
                AnonymousReachedMockService = mocks.Sum(mock => mock.Calls) > before,
                LiveWrite = false
            });
        }
        foreach (var path in new[] { "/api/expenses/bank-accounts?companyId=2", "/api/bank-transfers/1" })
        {
            using var response = await client.GetAsync(path);
            var text = await response.Content.ReadAsStringAsync();
            results.Add(new
            {
                ProviderConfiguration = provider, DatabaseEngine = "SqlServer LocalDB fixtures",
                Verb = "GET", Path = path, Status = (int)response.StatusCode,
                ScopeCompanyIds = new[] { 1 },
                ReturnedOtherCompany = response.IsSuccessStatusCode &&
                    (text.Contains("\"companyId\":2") || text.Contains("\"destinationCompanyId\":2")),
                LiveWrite = false
            });
        }
        await app.StopAsync();
    }
    Directory.CreateDirectory("tmp/code-review");
    var json = JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
    await File.WriteAllTextAsync("tmp/code-review/remaining-access-isolated-repros.json", json);
    Console.WriteLine(json);
    Console.WriteLine("Isolated access review completed; live records and grants were never used by the test hosts.");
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

public sealed class PermittedCompanyOne : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                IsAdmin = false, ActorId = "isolated-viewer", CompanyIds = new[] { 1 },
                Branches = new[] { new { Name = "Allowed", AccountingCompanyId = 1 } }
            })
        });
    }
}
