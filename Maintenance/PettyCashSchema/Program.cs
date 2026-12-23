using System.Text.Json;
using ExpenseService.API.Data;
using ExpenseService.API.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;

const string target = "20261217195836_AddPettyCashTracker";
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "ExpenseService.API"))
    .AddJsonFile("appsettings.json")
    .AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(ExpenseDbContext).Assembly)
    .AddEnvironmentVariables()
    .Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ConnectTimeout = 10
};
if (connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("This schema update is restricted to SparkFinance.");
}
var options = new DbContextOptionsBuilder<ExpenseDbContext>()
    .UseSqlServer(connection.ConnectionString, sql => sql.MigrationsHistoryTable("__ExpenseMigrationsHistory", "expenses"))
    .Options;
await using var context = new ExpenseDbContext(options);
var pending = (await context.Database.GetPendingMigrationsAsync()).ToArray();
Console.WriteLine("Pending expense migrations: " + string.Join(", ", pending));
async Task<object> Snapshot()
{
    return new
    {
        Expenses = await context.Expenses.CountAsync(),
        Journals = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM accounting.JournalEntries").SingleAsync(),
        BankTransactions = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync()
    };
}
var before = JsonSerializer.Serialize(await Snapshot());
Console.WriteLine("Financial record counts before: " + before);
if (args.Contains("--apply-cash-bank-optional"))
{
    const string cashMigration = "20261218092426_AllowCashExpensesWithoutBank";
    if (pending.Length == 1 && pending[0] == cashMigration)
    {
        await context.GetService<IMigrator>().MigrateAsync(cashMigration);
        Console.WriteLine("Applied only the cash-without-bank check-constraint migration.");
    }
    else if (pending.Length == 0 && (await context.Database.GetAppliedMigrationsAsync()).Contains(cashMigration))
    {
        Console.WriteLine("Cash-without-bank constraint already applied; no changes made.");
    }
    else
    {
        throw new InvalidOperationException("Unexpected migrations need review; no schema changes made.");
    }
}
if (args.Contains("--check-carry-forward"))
{
    var service = new PettyCashService(context);
    var december = JsonSerializer.SerializeToElement(await service.GetAsync(2, "INR", new DateOnly(2026, 12, 1), default));
    var january = JsonSerializer.SerializeToElement(await service.GetAsync(2, "INR", new DateOnly(2027, 1, 1), default));
    Console.WriteLine("December: " + december);
    Console.WriteLine("January: " + january);
    if (december.GetProperty("Remaining").GetDecimal() != 19400 ||
        january.GetProperty("Opening").GetDecimal() != december.GetProperty("Remaining").GetDecimal() ||
        january.GetProperty("Added").GetDecimal() != 0 || january.GetProperty("Spent").GetDecimal() != 0 ||
        january.GetProperty("Remaining").GetDecimal() != 19400)
    {
        throw new InvalidOperationException("The expected petty cash carry-forward needs review.");
    }
    Console.WriteLine("PASS: December remaining INR 19,400 carries into January 2027 automatically, with no new funding or spending records.");
}
if (args.Contains("--check-spending-600"))
{
    var spending = await context.PettyCashSpendings.AsNoTracking()
        .Where(row => row.CompanyId == 2 && row.Currency == "INR")
        .Select(row => new { row.Id, row.Date, row.PaidTo, row.Amount, row.Status })
        .ToListAsync();
    Console.WriteLine("Saved tracker spending: " + JsonSerializer.Serialize(spending));
    Console.WriteLine("Tracker balance: " + JsonSerializer.Serialize(await new PettyCashService(context)
        .GetAsync(2, "INR", new DateOnly(2026, 12, 1), default)));
    var duplicateExpense = await context.Expenses.CountAsync(row => row.CompanyId == 2 && row.Amount == 600);
    var duplicateJournal = await context.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS Value FROM accounting.JournalEntries
        WHERE CompanyId=2 AND EntryDate>='2026-12-18' AND (TotalDebit=600 OR TotalCredit=600)
        """).SingleAsync();
    var duplicateBank = await context.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS Value FROM banking.BankTransactions
        WHERE CompanyId=2 AND TransactionDate>='2026-12-18' AND Amount=600
        """).SingleAsync();
    var cashLedger = await context.Database.SqlQuery<decimal>($"""
        SELECT COALESCE(SUM(l.BaseDebitAmount-l.BaseCreditAmount),0) AS Value
        FROM accounting.JournalEntryLines l
        JOIN accounting.JournalEntries j ON j.Id=l.JournalEntryId
        JOIN accounting.Accounts a ON a.Id=l.AccountId AND a.CompanyId=j.CompanyId
        WHERE j.CompanyId=2 AND j.Status IN('Posted','Reversed') AND j.EntryDate<='2026-12-18'
            AND a.SystemKey='CASH_ON_HAND'
        """).SingleAsync();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Additional600Expenses = duplicateExpense,
        Additional600Journals = duplicateJournal,
        Additional600BankMovements = duplicateBank,
        CashOnHandLedgerBalance = cashLedger
    }));
    if (spending.Count(row => row.Amount == 600 && row.Status == "Recorded") != 1 ||
        duplicateExpense != 0 || duplicateJournal != 0 || duplicateBank != 0 || cashLedger != -20000)
    {
        throw new InvalidOperationException("The spending or ledger results need review.");
    }
}
if (args.Contains("--use-exp3-starting-funding"))
{
    await using var transaction = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
    await PettyCashService.LockAsync(context, 2, "INR", default);
    var expense = await context.Expenses.SingleAsync(row => row.Id == 3);
    if (expense.CompanyId != 2 || expense.Currency != "INR" || expense.Amount != 20000 ||
        expense.Status != "Recorded" || expense.PaymentMode != "Cash" || expense.Supplier != "Blinkit")
    {
        throw new InvalidOperationException("EXP-3 no longer matches the user-approved starting cash allocation.");
    }
    var journals = await context.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS Value FROM accounting.JournalEntries
        WHERE CompanyId=2 AND Source='Expense' AND SourceDocumentId='3'
            AND Status='Posted' AND Currency='INR' AND TotalDebit=20000 AND TotalCredit=20000
        """).SingleAsync();
    if (journals != 1)
    {
        throw new InvalidOperationException("Review the original EXP-3 accounting entry before allocating it to the tracker.");
    }
    expense.IsPettyCashFunding = true;
    await context.SaveChangesAsync();
    await PettyCashService.ValidateBalanceAsync(context, 2, "INR", default);
    await transaction.CommitAsync();
    Console.WriteLine("Existing EXP-3 marked as starting petty cash; no expense, journal or bank movement created.");
    Console.WriteLine(JsonSerializer.Serialize(await new PettyCashService(context).GetAsync(2, "INR", new DateOnly(2026, 12, 1), default)));
}
if (args.Contains("--inspect-funding"))
{
    var expenses = await context.Expenses.AsNoTracking()
        .Select(row => new { row.Id, row.CompanyId, row.Supplier, row.Category, row.Date, row.Amount, row.Currency, row.Status, row.PaymentMode, row.IsPettyCashFunding })
        .ToListAsync();
    Console.WriteLine(JsonSerializer.Serialize(expenses));
    Console.WriteLine("Tracker spending rows: " + await context.PettyCashSpendings.CountAsync());
}
if (args.Contains("--apply"))
{
    // These reviewed predecessors only add PaymentMode if absent. They never update records.
    string[] reviewed = ["20261215200000_AddExpensePaymentMode", "20261215203000_AddExpenseClaimPaymentMode", target];
    if (pending.Contains(target) && pending.All(reviewed.Contains))
    {
        await context.GetService<IMigrator>().MigrateAsync(target);
        Console.WriteLine("Applied the petty cash schema and reviewed idempotent PaymentMode schema prerequisites.");
    }
    else if (pending.Length == 0 && (await context.Database.GetAppliedMigrationsAsync()).Contains(target))
    {
        Console.WriteLine("Petty cash schema already applied; no changes made.");
    }
    else
    {
        throw new InvalidOperationException("Other migrations need review; no schema changes were made.");
    }
    Console.WriteLine("Tracker rows: " + await context.PettyCashSpendings.CountAsync());
    Console.WriteLine("Flagged funding expenses: " + await context.Expenses.CountAsync(row => row.IsPettyCashFunding));
}
var after = JsonSerializer.Serialize(await Snapshot());
Console.WriteLine("Financial record counts after: " + after);
if (before != after)
{
    throw new InvalidOperationException("Financial records changed during the schema check; review concurrent activity.");
}
