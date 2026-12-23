using System.Text.Json;
using AccountingService.API.Data;
using AccountingService.API.DTOs;
using AccountingService.API.Repositories;
using AccountingService.API.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

var config = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var connection = new SqlConnectionStringBuilder(config.GetConnectionString("DefaultConnection"))
{
    ConnectTimeout = 10, ApplicationName = "ReadOnlyExpenseReportCheck"
};
await using var db = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection.ConnectionString).Options);
db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
if (args.Contains("--reconciliation-only"))
{
    var result = await new ReconciliationReportService(db).GetAsync(2, new DateOnly(2026,12,18), default);
    Console.WriteLine(JsonSerializer.Serialize(result.Checks.Where(row => row.Status == "Issue").Select(row => new { row.Id,row.Title,row.Reference,row.Expected,row.Actual,row.Difference,row.Explanation }),new JsonSerializerOptions { WriteIndented=true }));
    return;
}
var from = new DateOnly(2026, 12, 1);
var to = new DateOnly(2026, 12, 18);
var output = Path.Combine(Directory.GetCurrentDirectory(), "tmp", "code-review", "expense-report-check");
var json = new JsonSerializerOptions { WriteIndented = true };
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + message);
    Console.WriteLine("PASS: " + message);
}
var source = await db.JournalEntries.Include(row => row.Lines)
    .Where(row => row.CompanyId == 2 && row.SourceDocumentId == "3" && row.Source == AccountingService.API.Models.JournalEntrySource.Expense)
    .SingleAsync();
Check(source.Status == AccountingService.API.Models.JournalEntryStatus.Posted && source.Lines.Count == 2 && source.TotalDebit == 20000 && source.TotalCredit == 20000,
    "EXP-3 has one balanced posted journal, debit/credit INR 20,000.");
var cashId = await db.Accounts.Where(row => row.CompanyId == 2 && row.SystemKey == "CASH_ON_HAND").Select(row => row.Id).SingleAsync();
var expenseId = source.Lines.Single(row => row.DebitAmount == 20000).AccountId;
var expenseAccount = await db.Accounts.SingleAsync(row => row.Id == expenseId);
var ledgerService = new GeneralLedgerService(new GeneralLedgerRepository(db));
var cash = await ledgerService.GetAsync(new GeneralLedgerQueryDto { CompanyId = 2, AccountId = cashId, FromDate = from, ToDate = to, PageSize = 100 }, default);
var expense = await ledgerService.GetAsync(new GeneralLedgerQueryDto { CompanyId = 2, AccountId = expenseId, FromDate = from, ToDate = to, PageSize = 100 }, default);
Check(cash.Data.Count(row => row.JournalEntryId == source.Id && row.BaseCredit == 20000) == 1,
    "Cash on Hand General Ledger includes EXP-3 once, credit INR 20,000.");
Check(expense.Data.Count(row => row.JournalEntryId == source.Id && row.BaseDebit == 20000) == 1,
    "General Expenses ledger includes EXP-3 once, debit INR 20,000.");
var trial = await new TrialBalanceService(new TrialBalanceRepository(db)).GetAsync(new TrialBalanceQueryDto { CompanyId = 2, AsAtDate = to, PageSize = 100 }, default);
var cashTrial = trial.Data.Single(row => row.AccountId == cashId);
var expenseTrial = trial.Data.Single(row => row.AccountId == expenseId);
Check(cashTrial.CreditMovement >= 20000 && expenseTrial.DebitMovement >= 20000,
    "Trial Balance includes the Cash on Hand credit and General Expenses debit.");
Console.WriteLine("Trial Balance balanced: " + trial.IsBalanced + "; difference: " + trial.Difference);
var statements = await new FinancialReportService(db).GetAsync(2, from, to, default);
var expenseStatement = statements.ExpenseAccounts.Single(row => row.Code == expenseAccount.Code);
var cashStatement = statements.AssetAccounts.Single(row => row.Code == "1110");
Check(expenseStatement.Amount >= 20000, "Profit & Loss includes INR 20,000 in General Expenses.");
Check(cashStatement.Amount == cash.OpeningBalance + cash.PeriodDebit - cash.PeriodCredit,
    "Balance Sheet Cash on Hand agrees with the General Ledger.");
Check(statements.CashAccounts.Single(row => row.Code == "1110").Amount == cashStatement.Amount && statements.CashCredits >= 20000,
    "Cash movement report includes the INR 20,000 cash outflow.");
Check(!source.Lines.Any(row => statements.BankAccounts.Any(bank => bank.Code == db.Accounts.First(account => account.Id == row.AccountId).Code)),
    "EXP-3 does not post to a bank ledger.");
var bankNet = await db.Database.SqlQuery<decimal>($"""
    SELECT COALESCE(SUM(CASE WHEN Direction=1 THEN Amount ELSE -Amount END),0) AS Value
    FROM banking.BankTransactions WHERE Status='Posted' AND (Id=203 OR ReversalOfTransactionId=203)
    """).SingleAsync();
Check(bankNet == 0, "Original incorrect bank withdrawal and its reversal net to zero.");
var reconcile = await new ReconciliationReportService(db).GetAsync(2, to, default);
var expenseChecks = reconcile.Checks.Where(row => row.Reference == source.Reference || row.Reference == source.EntryNumber).ToList();
await File.WriteAllTextAsync(Path.Combine(output, "accounting-results.json"), JsonSerializer.Serialize(new
{
    Company = "Amnikon - Turbhe", From = from, To = to,
    Journal = source.EntryNumber,
    CashLedger = new { cash.PeriodDebit, cash.PeriodCredit, cash.ClosingBalance, cash.ClosingBalanceSide },
    ExpenseLedger = new { expense.PeriodDebit, expense.PeriodCredit },
    Trial = new { trial.IsBalanced, trial.Difference, cashTrial, expenseTrial },
    ProfitLoss = new { GeneralExpenses = expenseStatement.Amount, statements.Expenses, statements.Profit },
    BalanceSheet = new { CashOnHand = cashStatement.Amount, statements.BalanceDifference },
    CashMovement = new { statements.CashOpening, statements.CashDebits, statements.CashCredits, statements.CashClosing },
    BankNetFromEXP3 = bankNet, ReconciliationForEXP3 = expenseChecks,
    OtherReconciliationIssues = reconcile.Checks.Count(row => row.Status == "Issue")
}, json));
Console.WriteLine("Cash on Hand closing: " + cashStatement.Amount);
Console.WriteLine("General Expenses in P&L: " + expenseStatement.Amount);
Console.WriteLine("EXP-3 reconciliation checks: " + JsonSerializer.Serialize(expenseChecks));
Console.WriteLine("Other reconciliation issues: " + reconcile.Checks.Count(row => row.Status == "Issue"));
