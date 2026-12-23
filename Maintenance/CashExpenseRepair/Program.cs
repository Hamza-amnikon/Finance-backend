using System.Reflection;
using System.Text.Json;
using BankingService.API.Data;
using BankingService.API.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

var root = Directory.GetCurrentDirectory();
var config = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(root, "BankingService.API"))
    .AddJsonFile("appsettings.json")
    .AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(BankingDbContext).Assembly)
    .AddEnvironmentVariables()
    .Build();
var connection = new SqlConnectionStringBuilder(config.GetConnectionString("DefaultConnection")) { ConnectTimeout = 10 };
if (connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("This repair is restricted to the reviewed SparkFinance database.");
}
await using var context = new BankingDbContext(new DbContextOptionsBuilder<BankingDbContext>().UseSqlServer(connection.ConnectionString).Options);
async Task<object> Snapshot()
{
    return new
    {
        Expense = await context.Database.SqlQuery<ExpenseCheck>($"""
            SELECT Id,CompanyId,Amount,Currency,Status,PaymentMode,BankAccountId
            FROM expenses.Expenses WHERE Id=3
            """).SingleAsync(),
        TotalExpenseRecords = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM expenses.Expenses").SingleAsync(),
        Link = await context.PaymentBankingLinks.AsNoTracking().SingleAsync(row => row.Source == "Expense" && row.SourcePaymentId == 3),
        Journal = await context.Database.SqlQuery<JournalCheck>($"""
            SELECT j.Id,j.Status,j.TotalDebit,j.TotalCredit,l.AccountId,a.Code,a.Name,l.DebitAmount,l.CreditAmount
            FROM accounting.JournalEntries j JOIN accounting.JournalEntryLines l ON l.JournalEntryId=j.Id
            JOIN accounting.Accounts a ON a.Id=l.AccountId
            WHERE j.CompanyId=2 AND j.Source='Expense' AND j.SourceDocumentId='3'
            """).ToListAsync(),
        Bank = await context.BankTransactions.AsNoTracking()
            .Where(row => row.Id == 203 || row.ReversalOfTransactionId == 203)
            .Select(row => new { row.Id, row.CompanyId, row.BankAccountId, row.Status, row.Direction, row.Amount, row.Currency, row.ReversalOfTransactionId })
            .ToListAsync(),
        CashAccount = await context.AccountingAccounts.AsNoTracking()
            .Where(row => row.CompanyId == 2 && (row.SystemKey == "CASH_ON_HAND" || row.Code == "5290"))
            .Select(row => new { row.Id, row.Code, row.Name, row.SystemKey, row.Type, row.IsActive, row.IsPostingAccount })
            .ToListAsync(),
        ReconciliationMatches = await context.BankStatementLines.CountAsync(row => row.MatchedBankTransactionId == 203)
    };
}
if (args.Contains("--install-cash-protection"))
{
    await CashExpenseBankingProtection.InstallAsync(context, default);
    Console.WriteLine("Cash expense bank-link protection installed. Existing financial records unchanged.");
    return;
}
if (args.Contains("--verify-exp-3"))
{
    var posting = await context.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS Value FROM accounting.JournalEntries j
        WHERE j.CompanyId=2 AND j.Source='Expense' AND j.SourceDocumentId='3' AND j.Status='Posted'
            AND j.TotalDebit=20000 AND j.TotalCredit=20000
            AND (SELECT SUM(l.CreditAmount-l.DebitAmount) FROM accounting.JournalEntryLines l
                JOIN accounting.Accounts a ON a.Id=l.AccountId
                WHERE l.JournalEntryId=j.Id AND a.CompanyId=2 AND a.SystemKey='CASH_ON_HAND')=20000
        """).SingleAsync();
    var bankNet = await context.Database.SqlQuery<decimal>($"""
        SELECT SUM(CASE WHEN Direction=1 THEN Amount ELSE -Amount END) AS Value
        FROM banking.BankTransactions WHERE Status='Posted' AND (Id=203 OR ReversalOfTransactionId=203)
        """).SingleAsync();
    var reversals = await context.BankTransactions.CountAsync(row => row.ReversalOfTransactionId == 203);
    var savedLink = await context.PaymentBankingLinks.AsNoTracking().SingleAsync(row => row.Source == "Expense" && row.SourcePaymentId == 3);
    var expenseCopies = await context.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS Value FROM expenses.Expenses
        WHERE RequestId=(SELECT RequestId FROM expenses.Expenses WHERE Id=3)
        """).SingleAsync();
    if (posting != 1 || bankNet != 0 || reversals != 1 || expenseCopies != 1 ||
        savedLink.State != "Reversed" || savedLink.AccountingState != "Posted" || savedLink.AccountingJournalEntryId != 27)
    {
        throw new InvalidOperationException("EXP-3 correction verification failed.");
    }
    var periodCredit = await context.Database.SqlQuery<decimal>($"""
        SELECT COALESCE(SUM(l.BaseCreditAmount),0) AS Value
        FROM accounting.JournalEntryLines l JOIN accounting.JournalEntries j ON j.Id=l.JournalEntryId
        JOIN accounting.Accounts a ON a.Id=l.AccountId
        WHERE j.CompanyId=2 AND a.CompanyId=2 AND a.SystemKey='CASH_ON_HAND' AND j.Status IN ('Posted','Reversed')
            AND j.EntryDate>='20261201' AND j.EntryDate<='20261217'
        """).SingleAsync();
    Console.WriteLine("PASS: EXP-3 has exactly one balanced posted journal crediting Cash on Hand INR 20,000.");
    Console.WriteLine("PASS: One bank reversal offsets the original withdrawal; net bank effect is zero.");
    Console.WriteLine("PASS: One original expense remains, with a stable posted accounting link.");
    Console.WriteLine("Cash on Hand period credit (01-17 Dec 2026): INR " + periodCredit.ToString("0.00"));
    return;
}
var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
if (!args.Contains("--apply-exp-3"))
{
    Console.WriteLine(JsonSerializer.Serialize(await Snapshot(), jsonOptions));
    return;
}
var expense = await context.Database.SqlQuery<ExpenseCheck>($"""
    SELECT Id,CompanyId,Amount,Currency,Status,PaymentMode,BankAccountId
    FROM expenses.Expenses WHERE Id=3
    """).SingleAsync();
var link = await context.PaymentBankingLinks.AsNoTracking().SingleAsync(row => row.Source == "Expense" && row.SourcePaymentId == 3);
if (expense.CompanyId != 2 || expense.Amount != 20000m || expense.Currency != "INR" ||
    expense.Status != "Recorded" || expense.PaymentMode != "Cash" || expense.BankAccountId != 2 || link.BankTransactionId != 203)
{
    throw new InvalidOperationException("EXP-3 no longer matches the reviewed correction. No repair performed.");
}
var output = Path.Combine(root, "tmp", "code-review", "cash-expense-repair");
Directory.CreateDirectory(output);
var beforePath = Path.Combine(output, "before.json");
if (!File.Exists(beforePath))
{
    await File.WriteAllTextAsync(beforePath, JsonSerializer.Serialize(await Snapshot(), jsonOptions));
}
var worker = new PaymentBankingService(context, Options.Create(new PaymentBankingOptions()),
    DispatchProxy.Create<IPaymentAccountingApiService, RejectCalls>(),
    DispatchProxy.Create<IBankingExchangeRateService, RejectCalls>(), TimeProvider.System,
    NullLogger<PaymentBankingService>.Instance);
await worker.ProcessAsync("Expense", 3, default, correctCashBankWithdrawal: true);
context.ChangeTracker.Clear();
var after = JsonSerializer.Serialize(await Snapshot(), jsonOptions);
await File.WriteAllTextAsync(Path.Combine(output, "after.json"), after);
Console.WriteLine(after);

public sealed class ExpenseCheck
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public string Status { get; set; } = "";
    public string PaymentMode { get; set; } = "";
    public int? BankAccountId { get; set; }
}

public sealed class JournalCheck
{
    public int Id { get; set; }
    public string Status { get; set; } = "";
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public int AccountId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal DebitAmount { get; set; }
    public decimal CreditAmount { get; set; }
}

public class RejectCalls : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        throw new InvalidOperationException("Cash repair must not call external payment APIs.");
    }
}
