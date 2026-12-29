extern alias ExpenseApi;
extern alias SalesApi;
extern alias DashboardApi;
extern alias BankApi;

using System.Collections;
using System.Reflection;
using System.Text.Json;
using AccountingService.API.Controllers;
using AccountingService.API.Data;
using AccountingService.API.DTOs;
using AccountingService.API.Repositories;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ExpenseContext = ExpenseApi::ExpenseService.API.Data.ExpenseDbContext;
using ExpenseReports = ExpenseApi::ExpenseService.API.Controllers.ExpenseReportsController;
using CashService = ExpenseApi::ExpenseService.API.Services.PettyCashService;
using CashController = ExpenseApi::ExpenseService.API.Controllers.PettyCashController;
using CashFilter = ExpenseApi::ExpenseService.API.Services.PettyCashAccessFilter;
using ExpenseScope = ExpenseApi::SparkFinance.Http.FinanceCompanyScope;
using ExpensePageFilter = ExpenseApi::SparkFinance.Http.FinancePageAccessFilter;
using SalesContext = SalesApi::SalesInvoiceService.API.Data.SalesInvoiceDbContext;
using SalesReports = SalesApi::SalesInvoiceService.API.Controllers.SalesReportsController;
using SalesScope = SalesApi::SparkFinance.Http.FinanceCompanyScope;
using SalesPageFilter = SalesApi::SparkFinance.Http.FinancePageAccessFilter;
using DashboardContext = DashboardApi::DashboardService.API.Data.DashboardDbContext;
using Dashboard = DashboardApi::DashboardService.API.Services.DashboardService;
using DashboardBranch = DashboardApi::DashboardService.API.Services.DashboardBranch;
using DashboardRate = DashboardApi::DashboardService.API.Services.DashboardExchangeRateDto;
using DashboardRates = DashboardApi::DashboardService.API.Services.IDashboardExchangeRateService;
using BankContext = BankApi::BankingService.API.Data.BankingDbContext;
using BankAccounts = BankApi::BankingService.API.Services.BankAccountService;
using BankAccountRepo = BankApi::BankingService.API.Repositories.BankAccountRepository;
using BankTransactionRepo = BankApi::BankingService.API.Repositories.BankTransactionRepository;

// Read-only diagnostic. Calls production calculation services/controllers directly.
// No workers, mutation actions, live-user sessions or EF auditing interceptors are loaded.
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationIntent = ApplicationIntent.ReadOnly,
    ApplicationName = "FinanceReadOnlyZeroBalanceVerification",
    ConnectTimeout = 10
};
if (connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database.");
}
await using var accounting = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection.ConnectionString).Options);
await using var expenses = new ExpenseContext(new DbContextOptionsBuilder<ExpenseContext>().UseSqlServer(connection.ConnectionString).Options);
await using var sales = new SalesContext(new DbContextOptionsBuilder<SalesContext>().UseSqlServer(connection.ConnectionString).Options);
await using var dashboardContext = new DashboardContext(new DbContextOptionsBuilder<DashboardContext>().UseSqlServer(connection.ConnectionString).Options);
await using var banking = new BankContext(new DbContextOptionsBuilder<BankContext>().UseSqlServer(connection.ConnectionString).Options);
var today = DateOnly.FromDateTime(DateTime.Today);
var from = new DateOnly(today.Year, 1, 1);
var month = new DateOnly(today.Year, today.Month, 1);
var companies = await accounting.Companies.AsNoTracking().OrderBy(row => row.Id).ToListAsync();
var ledger = new GeneralLedgerService(new GeneralLedgerRepository(accounting));
var trialBalance = new TrialBalanceService(new TrialBalanceRepository(accounting));
var financial = new FinancialReportService(accounting);
var tax = new TaxReportService(accounting);
var reconciliation = new ReconciliationReportService(accounting);
var pettyCash = new CashService(expenses);
var bankAccounts = new BankAccounts(new BankAccountRepo(banking), new BankTransactionRepo(banking));
var dashboard = new Dashboard(dashboardContext, new SavedDashboardRates(connection.ConnectionString), NullLogger<Dashboard>.Instance);
var results = new List<object>();
var totalMoneyFields = 0;
var ledgerAccounts = 0;
var reconReviews = new List<object>();
var reconciliationCheckCounts = new List<object>();
void Zero(string label, object? value)
{
    var inspected = 0;
    void Visit(object? current, string path, string propertyName = "")
    {
        if (current == null || current is string || current is DateOnly || current is DateTime || current is DateTimeOffset || current is Guid)
        {
            return;
        }
        if (current is decimal amount)
        {
            if (propertyName is "Rate" or "RateToInr" or "BookingRate" or "ExchangeRate" or "Percentage")
            {
                return;
            }
            inspected++;
            if (amount != 0)
            {
                throw new InvalidOperationException($"Nonzero amount: {label} {path} = {amount}");
            }
            return;
        }
        if (current is IEnumerable sequence)
        {
            var index = 0;
            foreach (var item in sequence)
            {
                Visit(item, path + "[" + index++ + "]", propertyName);
            }
            return;
        }
        if (current.GetType().IsValueType)
        {
            return;
        }
        foreach (var property in current.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0))
        {
            Visit(property.GetValue(current), path + "." + property.Name, property.Name);
        }
    }
    Visit(value, "result");
    totalMoneyFields += inspected;
    results.Add(new { label, monetaryFields = inspected, zero = true });
    Console.WriteLine("PASS: " + label + " (" + inspected + " monetary fields zero)");
}
object Value(IActionResult result)
{
    return result is OkObjectResult ok ? ok.Value! : throw new InvalidOperationException("Report did not return OK: " + result.GetType().Name);
}
foreach (var company in companies)
{
    Zero(company.Name + " financial statements / profit and loss / balance sheet / cash flow", await financial.GetAsync(company.Id, from, today, default));
    Zero(company.Name + " trial balance including zero accounts", await trialBalance.GetAsync(new TrialBalanceQueryDto
    {
        CompanyId = company.Id, AsAtDate = today, IncludeZeroBalances = true, PageSize = 100
    }, default));
    Zero(company.Name + " tax report", await tax.GetAsync(company.Id, from, today, default));
    var recon = await reconciliation.GetAsync(company.Id, today, default);
    reconciliationCheckCounts.Add(new { companyId = company.Id, checks = recon.Checks.Count });
    Zero(company.Name + " accounting reconciliation", recon);
    reconReviews.AddRange(recon.Checks.Where(row => row.Status != "Matched").Select(row => (object)new { companyId = company.Id, row.Title, row.Status, row.Explanation }));
    var accounts = await accounting.Accounts.AsNoTracking().Where(row => row.CompanyId == company.Id && row.IsPostingAccount && row.IsActive).ToListAsync();
    foreach (var account in accounts)
    {
        var result = await ledger.GetAsync(new GeneralLedgerQueryDto { CompanyId = company.Id, AccountId = account.Id, FromDate = from, ToDate = today }, default);
        Zero(company.Name + " ledger " + account.Code, result);
        ledgerAccounts++;
    }
    Zero(company.Name + " Cash On Hand this month", await pettyCash.GetAsync(company.Id, company.Currency, month, default));
    Zero(company.Name + " Cash On Hand next-month carry-forward", await pettyCash.GetAsync(company.Id, company.Currency, month.AddMonths(1), default));
    var branchRows = await accounting.Set<AccountingService.API.Models.LedgerBranchAccessLookup>().AsNoTracking()
        .Where(row => row.AccountingCompanyId == company.Id).ToListAsync();
    var branches = branchRows.Select(row => new DashboardBranch(row.Id, company.Id, row.Name, company.Currency)).ToList();
    foreach (var branch in branches)
    {
        Zero(company.Name + " Branch Comparison / dashboard", await dashboard.GetSummaryAsync(from, today, branch.BranchName, company.Currency, default, branches));
    }
    var bankIds = await banking.BankAccounts.AsNoTracking().Where(row => row.CompanyId == company.Id).Select(row => row.Id).ToListAsync();
    foreach (var id in bankIds)
    {
        var balance = await bankAccounts.GetBalanceAsync(id, default) ?? throw new InvalidOperationException("Bank account lookup failed.");
        if (!balance.IsOpeningBalanceConfigured)
        {
            results.Add(new { label = company.Name + " bank register", state = "Opening balance unconfigured after reset; UI prompts for opening balance" });
            Console.WriteLine("INFO: " + company.Name + " bank register has no configured opening balance; amounts are not calculated by the bank-card UI.");
        }
        else
        {
            Zero(company.Name + " bank register", balance);
        }
    }
}
var salesHttp = new DefaultHttpContext();
salesHttp.Items[typeof(SalesPageFilter)] = new SalesScope(200, null) { IsAdmin = true };
var salesController = new SalesReports(sales) { ControllerContext = new ControllerContext { HttpContext = salesHttp } };
var salesResult = Value(await salesController.Get(from, today, default));
var salesJson = JsonSerializer.SerializeToElement(salesResult, new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (salesJson.GetProperty("documents").GetArrayLength() != 0 || salesJson.GetProperty("receipts").GetArrayLength() != 0)
{
    throw new InvalidOperationException("Sales report contains transaction records.");
}
Zero("Sales report, all companies (empty documents and receipts)", salesResult);
var expenseHttp = new DefaultHttpContext();
expenseHttp.Items[typeof(ExpensePageFilter)] = new ExpenseScope(200, null) { IsAdmin = true };
var expenseController = new ExpenseReports(expenses, NullLogger<ExpenseReports>.Instance) { ControllerContext = new ControllerContext { HttpContext = expenseHttp } };
var expenseResult = Value(await expenseController.Get(from, today, default));
if (JsonSerializer.SerializeToElement(expenseResult, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("rows").GetArrayLength() != 0)
{
    throw new InvalidOperationException("Expense report contains transaction records.");
}
Zero("Expense report, all companies (empty rows)", expenseResult);
var agingHttp = new DefaultHttpContext();
agingHttp.Items[typeof(LedgerAccess)] = new LedgerAccess(200, true, []);
var aging = new AgingReportsController(accounting, NullLogger<AgingReportsController>.Instance) { ControllerContext = new ControllerContext { HttpContext = agingHttp } };
var agingResult = Value(await aging.Get(today, default));
if (JsonSerializer.SerializeToElement(agingResult, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("rows").GetArrayLength() != 0)
{
    throw new InvalidOperationException("Aging report contains outstanding balances.");
}
Zero("Receivables and payables aging (no outstanding rows)", agingResult);
var cashHttp = new DefaultHttpContext();
cashHttp.Items[typeof(CashFilter)] = new ExpenseScope(200, null) { IsAdmin = true };
var cash = new CashController(expenses, pettyCash) { ControllerContext = new ControllerContext { HttpContext = cashHttp } };
Zero("Cash On Hand summary cards for all companies", Value(await cash.Summary(default)));
Directory.CreateDirectory("tmp/data-reset");
await File.WriteAllTextAsync("tmp/data-reset/zero-balance-verification.json", JsonSerializer.Serialize(new
{
    checkedAtUtc = DateTime.UtcNow, companies = companies.Count, ledgerAccounts, totalMoneyFields, allMonetaryValuesZero = true,
    results, reconciliationReviewNotes = reconReviews, reconciliationCheckCounts, readOnly = true,
    coverage = "Actual calculation services/controllers with read-only SQL; no browser visual check or live-user impersonation"
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Verified {companies.Count} companies, {ledgerAccounts} ledger accounts and {totalMoneyFields} zero monetary values; no database writes.");

sealed class SavedDashboardRates(string connectionString) : DashboardRates
{
    public async Task<DashboardRate> GetRateAsync(string baseCurrency, string quoteCurrency, DateOnly? date, CancellationToken cancellationToken)
    {
        if (baseCurrency == quoteCurrency)
        {
            return new DashboardRate { Rate = 1, RateDate = date ?? DateOnly.FromDateTime(DateTime.Today), Source = "Same currency" };
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        async Task<decimal> Read(string currency)
        {
            if (currency == "INR")
            {
                return 1;
            }
            await using var command = new SqlCommand("SELECT TOP(1) RateToInr FROM finance.DailyExchangeRates WHERE Currency=@currency AND CheckDate<=@date ORDER BY CheckDate DESC", connection);
            command.Parameters.AddWithValue("@currency", currency);
            command.Parameters.AddWithValue("@date", (date ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue));
            return Convert.ToDecimal(await command.ExecuteScalarAsync(cancellationToken));
        }
        return new DashboardRate { Rate = await Read(baseCurrency) / await Read(quoteCurrency), RateDate = date ?? DateOnly.FromDateTime(DateTime.Today), Source = "Read-only saved rates" };
    }
}
