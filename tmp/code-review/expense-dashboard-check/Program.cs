using System.Text.Json;
using DashboardService.API.Data;
using DashboardService.API.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
var config=new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(),"DashboardService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json",true)
    .AddUserSecrets(typeof(DashboardDbContext).Assembly).AddEnvironmentVariables().Build();
await using var db=new DashboardDbContext(new DbContextOptionsBuilder<DashboardDbContext>().UseSqlServer(config.GetConnectionString("DefaultConnection")).Options);
var branches=await db.Database.SqlQuery<BranchRow>($"""
    SELECT b.Id AS BranchId,b.AccountingCompanyId AS CompanyId,b.Name AS BranchName,c.Currency
    FROM amnikon.Branches b JOIN expenses.Companies c ON c.Id=b.AccountingCompanyId
    WHERE b.IsActive=1 AND b.AccountingCompanyId=2
    """).ToListAsync();
var options=config.GetSection("ExchangeRates").Get<DashboardExchangeRateOptions>()!;
var baseUri=new Uri(options.BaseUrl.TrimEnd('/')+"/");
using var handler=new HttpClientHandler();
if(baseUri.IsLoopback) handler.ServerCertificateCustomValidationCallback=HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
using var client=new HttpClient(handler) { BaseAddress=baseUri,Timeout=TimeSpan.FromSeconds(15) };
using var cache=new MemoryCache(new MemoryCacheOptions());
var rates=new DashboardExchangeRateService(client,cache,Options.Create(options),TimeProvider.System);
var service=new DashboardService.API.Services.DashboardService(db,rates,NullLogger<DashboardService.API.Services.DashboardService>.Instance);
var report=await service.GetSummaryAsync(new DateOnly(2026,12,1),new DateOnly(2026,12,18),"Turbhe","INR",default,
    branches.Select(row=>new DashboardBranch(row.BranchId,row.CompanyId,row.BranchName,row.Currency)).ToList());
var sources=await db.Database.SqlQuery<SourceRow>($"""
    SELECT 'Expense' AS Source,CONVERT(int,Id) AS Id,Amount,Currency FROM expenses.Expenses
    WHERE CompanyId=2 AND Status='Recorded' AND Date BETWEEN '20261201' AND '20261218'
    UNION ALL
    SELECT 'Bill',Id,GrandTotal,Currency FROM purchases.Bills
    WHERE Branch='Turbhe' AND Status='Issued' AND BillDate BETWEEN '20261201' AND '20261218'
    """).ToListAsync();
if(sources.Count(row=>row.Source=="Expense"&&row.Id==3&&row.Amount==20000&&row.Currency=="INR")!=1)
    throw new Exception("EXP-3 contribution is missing or duplicated in the dashboard source.");
if(sources.All(row=>row.Currency=="INR")&&report.Expenses!=sources.Sum(row=>row.Amount))
    throw new Exception("Dashboard expense total disagrees with its scoped source documents.");
Console.WriteLine("PASS: Branch Comparison/dashboard includes EXP-3 once for Turbhe, INR 20,000.");
Console.WriteLine("Branch Comparison/dashboard total expenses: INR "+report.Expenses);
Console.WriteLine("Expense-only recorded sources: INR "+sources.Where(row=>row.Source=="Expense").Sum(row=>row.Amount));
Console.WriteLine("Rate warning: "+(report.RateWarning??"none"));
await File.WriteAllTextAsync("tmp/code-review/expense-report-check/dashboard-results.json",JsonSerializer.Serialize(new { report.Branch,report.Currency,report.Expenses,EXP3Contribution=20000,report.RateWarning },new JsonSerializerOptions { WriteIndented=true }));
public sealed class BranchRow { public int BranchId {get;set;} public int CompanyId {get;set;} public string BranchName {get;set;}=""; public string Currency {get;set;}=""; }
public sealed class SourceRow { public string Source {get;set;}=""; public int Id {get;set;} public decimal Amount {get;set;} public string Currency {get;set;}=""; }
