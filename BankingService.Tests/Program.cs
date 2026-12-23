using BankingService.API.Data;
using BankingService.API.DTOs;
using BankingService.API.Models;
using BankingService.API.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

if (args.Contains("--cash-expense-checks"))
{
    await CashExpenseChecks.RunAsync();
    return;
}

var server = Environment.GetEnvironmentVariable("BANKING_TEST_SERVER") ?? @"(localdb)\MSSQLLocalDB";
var database = "FinanceBranchBankingChecks_" + Guid.NewGuid().ToString("N");
var connection = new SqlConnectionStringBuilder
{
    DataSource = server,
    InitialCatalog = database,
    IntegratedSecurity = true,
    TrustServerCertificate = true,
    ConnectTimeout = 10
};
var options = new DbContextOptionsBuilder<BankingDbContext>().UseSqlServer(connection.ConnectionString).Options;
var clock = new CheckClock();
var settings = Options.Create(new PaymentBankingOptions { Enabled = true, CashModes = ["Cash"], DraftModes = ["Cheque"], PostedModes = ["NEFT", "RTGS"], Routes = [new() { Branches = ["Dubai"], Currency = "AED", BankAccountName = "Dubai test bank", TimeZoneId = "Arabian Standard Time" }, new() { Branches = ["Turbhe", "India", "Mumbai"], Currency = "INR", BankAccountName = "India test bank", TimeZoneId = "India Standard Time" }] });
int checks = 0;
void Check(
    bool condition,
    string name
)
{
    if (!condition)
    {
        throw new Exception("FAILED: " + name);
    }

    Console.WriteLine("PASS: " + name);
    checks++;
}

var matchingDate = new DateOnly(2026, 10, 22);
BankStatementLine Statement(string reference = "REF-100") => new()
{
    Reference = reference,
    TransactionDate = matchingDate,
    Direction = BankTransactionDirection.MoneyOut,
    Amount = 10m
};
BankTransaction MatchingEntry(int id = 1) => new()
{
    Id = id,
    Reference = "REF-100",
    TransactionDate = matchingDate,
    Direction = BankTransactionDirection.MoneyOut,
    Amount = 10m
};
var exactLine = Statement(" ref-100 ");
Check(
    BankStatementAutoMatcher.Match([exactLine], [MatchingEntry()]) == 1 && exactLine.MatchedBankTransactionId == 1,
    "Exact unique reference/date/direction/amount matches automatically"
);
Check(
    BankStatementAutoMatcher.Match([Statement()], [MatchingEntry(), MatchingEntry(2)]) == 0,
    "Duplicate bank candidates remain unmatched"
);
Check(
    BankStatementAutoMatcher.Match([Statement(), Statement()], [MatchingEntry()]) == 0,
    "Competing statement lines cannot consume the same transaction"
);
Check(
    BankStatementAutoMatcher.Match([Statement("")], [MatchingEntry()]) == 0,
    "Missing references remain available for manual review"
);
var differentDate = MatchingEntry();
differentDate.TransactionDate = matchingDate.AddDays(-1);
Check(
    BankStatementAutoMatcher.Match([Statement()], [differentDate]) == 0,
    "Different clearing dates require manual review"
);
var differentAmount = MatchingEntry();
differentAmount.Amount = 100m;
Check(
    BankStatementAutoMatcher.Match([Statement()], [differentAmount]) == 0,
    "Partial payment amount is matched exactly"
);
var differentDirection = MatchingEntry();
differentDirection.Direction = BankTransactionDirection.MoneyIn;
Check(
    BankStatementAutoMatcher.Match([Statement()], [differentDirection]) == 0,
    "Opposite direction is never matched"
);
Check(
    BankStatementAutoMatcher.Match([exactLine], [MatchingEntry()]) == 0 && exactLine.MatchedBankTransactionId == 1,
    "Existing matches are preserved on retry"
);
if (args.Contains("--matcher-only"))
{
    Console.WriteLine($"{checks} automatic matching checks passed.");
    return;
}

await using var context = new BankingDbContext(options);
var created = false;
try
{
    created = await context.Database.EnsureCreatedAsync();
    if (!created)
    {
        throw new Exception("Refusing to use an existing test database.");
    }

    await context.Database.ExecuteSqlRawAsync("IF SCHEMA_ID('expenses') IS NULL EXEC('CREATE SCHEMA expenses')");
    await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA purchases");
    await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA sales");
    await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA amnikon");
    await context.Database.ExecuteSqlRawAsync("""
        CREATE TABLE expenses.Companies (
            Id int PRIMARY KEY, Name nvarchar(160) NOT NULL, Currency nvarchar(3) NOT NULL);
        INSERT INTO expenses.Companies VALUES
            (10, 'Dubai test company', 'AED'),
            (20, 'India test company', 'INR');
        CREATE TABLE amnikon.Branches (
            Name nvarchar(100) NOT NULL,
            AccountingCompanyId int NOT NULL,
            IsActive bit NOT NULL);
        INSERT INTO amnikon.Branches VALUES
            ('Dubai', 10, 1),
            ('Turbhe', 20, 1),
            ('Mumbai', 20, 1),
            ('India', 20, 1);
        CREATE TABLE purchases.PaymentsMade (
            Id int PRIMARY KEY, RequestId uniqueidentifier NOT NULL, PaymentNumber nvarchar(50) NOT NULL,
            VendorId uniqueidentifier NULL, VendorName nvarchar(200) NOT NULL,
            BillId int NULL, BankAccountId int NULL, BankAmount decimal(18,4) NULL,
            BankCurrency nvarchar(3) NULL, Branch nvarchar(20) NOT NULL, Currency nvarchar(3) NOT NULL,
            Amount decimal(18,4) NOT NULL, PaymentMode nvarchar(50) NOT NULL,
            Reference nvarchar(200) NOT NULL,
            PaymentDate date NOT NULL, CreatedDate datetime2 NOT NULL, VoidedDate datetime2 NULL,
            Status nvarchar(20) NOT NULL, BankTransactionId int NULL);
        CREATE TABLE sales.SalesInvoices (
            Id int PRIMARY KEY, ClientId uniqueidentifier NULL,
            ClientName nvarchar(200), Branch nvarchar(20));
        CREATE TABLE sales.SalesInvoicePayments (
            Id int PRIMARY KEY, SalesInvoiceId int, RequestId uniqueidentifier NOT NULL, PaymentDate date NOT NULL,
            PaymentNumber nvarchar(50) NULL,
            Amount decimal(18,4) NOT NULL, Currency nvarchar(3) NOT NULL, PaymentMode nvarchar(50) NOT NULL,
            Reference nvarchar(200) NOT NULL, CreatedDate datetime2 NOT NULL,
            VoidedDate datetime2 NULL, Status nvarchar(20) NOT NULL,
            BankAccountId int NULL, BankAmount decimal(18,4) NULL,
            BankChargeAmount decimal(18,4) NOT NULL DEFAULT 0,
            BankCurrency nvarchar(3) NULL, BankTransactionId int NULL);
        CREATE TABLE expenses.Expenses (
            Id int PRIMARY KEY, RequestId uniqueidentifier NOT NULL, CompanyId int NOT NULL, BankAccountId int NULL,
            Supplier nvarchar(160) NOT NULL, Currency nvarchar(3) NOT NULL, Amount decimal(18,4) NOT NULL,
            Reference nvarchar(160) NOT NULL, Date date NOT NULL, CreatedDate datetime2 NOT NULL,
            ModifiedDate datetime2 NULL, Status nvarchar(20) NOT NULL, PaymentMode nvarchar(50) NOT NULL DEFAULT '');
        INSERT INTO sales.SalesInvoices VALUES
            (1,'00000000-0000-0000-0000-000000000001','Customer','Dubai');
        """);
    context.PaymentBankingSettings.Add(new PaymentBankingSettings { Id = 1, SourceAfterUtc = clock.GetUtcNow().UtcDateTime.AddHours(-1) });
    var dubai = new BankAccount
    {
        CompanyId = 10,
        AccountingAccountId = 111,
        Name = "Dubai test bank",
        Currency = "AED",
        CurrencyDecimalPlaces = 2,
        OpeningBalanceDate = new DateOnly(2026, 10, 1),
        OpeningBalance = 1000
    };
    var india = new BankAccount
    {
        CompanyId = 20,
        AccountingAccountId = 112,
        Name = "India test bank",
        Currency = "INR",
        CurrencyDecimalPlaces = 2,
        OpeningBalanceDate = new DateOnly(2026, 10, 1),
        OpeningBalance = 1000
    };
    context.BankAccounts.AddRange(dubai, india);
    await context.SaveChangesAsync();
    context.ChangeTracker.Clear();
    var accounting = new CheckAccountingService();
    var service = new PaymentBankingService(
        context,
        settings,
        accounting,
        new CheckExchangeRateService(),
        clock,
        NullLogger<PaymentBankingService>.Instance);
    async Task Made(
        int id,
        string branch,
        string currency,
        decimal amount,
        string mode = "RTGS",
        DateTime? createdAt = null,
        DateOnly? date = null
    )
    {
        var request = Guid.NewGuid();
        var number = "PM-TEST-" + id;
        var createdDate = createdAt ?? clock.GetUtcNow().UtcDateTime;
        var paymentDate = date ?? new DateOnly(2026, 10, 23);
        await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO purchases.PaymentsMade (Id,RequestId,PaymentNumber,VendorId,VendorName,BillId,Branch,Currency,Amount,PaymentMode,Reference,PaymentDate,CreatedDate,Status) VALUES({id},{request},{number},{Guid.Parse("00000000-0000-0000-0000-000000000002")},'Vendor',1,{branch},{currency},{amount},{mode},'TEST',{paymentDate},{createdDate},'Recorded')");
    }

    async Task<PaymentBankingLink> Link(
        string source,
        int id
    ) => await context.PaymentBankingLinks.AsNoTracking().SingleAsync(row => row.Source == source && row.SourcePaymentId == id);
    async Task<BankTransaction> Entry(
        string source,
        int id
    ) => await context.BankTransactions.AsNoTracking().SingleAsync(row => row.Id == context.PaymentBankingLinks.Where(link => link.Source == source && link.SourcePaymentId == id).Select(link => link.BankTransactionId).Single());
    await Made(1, "Turbhe", "INR", 10);
    await Made(2, "Dubai", "AED", 25, "NEFT");
    await Made(3, "Mumbai", "INR", 7);
    await Made(4, "India", "INR", 6);
    await Made(5, "Turbhe", "INR", 5, "Cash");
    await Made(6, "Turbhe", "INR", 9, "Cheque");
    await Made(7, "Dubai", "USD", 15);
    await Made(8, "Unknown branch", "INR", 15);
    await Made(9, "Turbhe", "INR", 100, createdAt: clock.GetUtcNow().UtcDateTime.AddDays(-1));
    var customerRequest = Guid.NewGuid();
    var now = clock.GetUtcNow().UtcDateTime;
    await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales.SalesInvoicePayments (Id,SalesInvoiceId,RequestId,PaymentDate,Amount,Currency,PaymentMode,Reference,CreatedDate,Status) VALUES(1,1,{customerRequest},'2026-10-23',20,'AED','RTGS','TEST',{now},'Recorded')");
    await context.Database.ExecuteSqlRawAsync("UPDATE sales.SalesInvoicePayments SET PaymentNumber='PAY-02-2026-000001' WHERE Id=1");
    var expenseRequest = Guid.NewGuid();
    await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO expenses.Expenses (Id,RequestId,CompanyId,BankAccountId,Supplier,Currency,Amount,Reference,Date,CreatedDate,ModifiedDate,Status) VALUES(1,{expenseRequest},{india.CompanyId},{india.Id},'Office supplies','INR',15,'EXP-REF','2026-10-23',{now},NULL,'Recorded')");
    var historicalExpenseRequest = Guid.NewGuid();
    await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO expenses.Expenses (Id,RequestId,CompanyId,BankAccountId,Supplier,Currency,Amount,Reference,Date,CreatedDate,ModifiedDate,Status) VALUES(2,{historicalExpenseRequest},{india.CompanyId},{india.Id},'Old office supplies','INR',4,'EXP-OLD','2026-10-20',{now.AddDays(-1)},NULL,'Recorded')");
    await service.RunOnceAsync(default);
    var outEntry = await Entry("Made", 1);
    Check(
        outEntry.Amount == 10 && outEntry.BankAccountId == india.Id && outEntry.Direction == BankTransactionDirection.MoneyOut && outEntry.Status == "Posted",
        "Partial payment posts only 10 INR to Indian bank"
    );
    Check(
        (await Entry("Made", 2)).BankAccountId == dubai.Id && (await Entry("Made", 2)).Currency == "AED",
        "Dubai AED routes to Dubai bank"
    );
    Check((await Entry("Made", 3)).BankAccountId == india.Id, "Mumbai alias routes to Indian bank");
    Check((await Entry("Made", 4)).BankAccountId == india.Id, "India alias routes to Indian bank");
    var incoming = await Entry("Received", 1);
    Check((await Link("Received", 1)).PaymentNumber == "PAY-02-2026-000001" &&
        incoming.Description.Contains("PAY-02-2026-000001"),
        "Banking links and bank descriptions retain the saved branch/year receipt number");
    Check(
        incoming.Amount == 20 && incoming.BankAccountId == dubai.Id && incoming.Direction == BankTransactionDirection.MoneyIn,
        "Received payment creates matching Money In"
    );
    var expenseEntry = await Entry("Expense", 1);
    Check(
        expenseEntry.Amount == 15 && expenseEntry.BankAccountId == india.Id && expenseEntry.Direction == BankTransactionDirection.MoneyOut && expenseEntry.Status == "Posted",
        "Recorded expense creates one posted Money Out transaction from its selected account"
    );
    Check(
        !await context.PaymentBankingLinks.AnyAsync(row => row.Source == "Expense" && row.SourcePaymentId == 2),
        "Historical expenses are not backfilled"
    );
    Check(
        (await Link("Made", 5)).State == "NoBank" && (await Link("Made", 5)).BankTransactionId == null,
        "Cash creates no bank transaction"
    );
    Check(
        (await Entry("Made", 6)).Status == "Draft" && (await Entry("Made", 6)).PostedDate == null,
        "Cheque stays Draft and does not affect posted balance"
    );
    Check(
        (await Link("Made", 7)).State == "NeedsReview" && (await Link("Made", 7)).BankTransactionId == null,
        "Currency mismatch never invents an exchange rate"
    );
    Check((await Link("Made", 8)).State == "NeedsReview", "Unknown branch never chooses an arbitrary bank");
    Check(
        !await context.PaymentBankingLinks.AnyAsync(row => row.Source == "Made" && row.SourcePaymentId == 9),
        "Historical payments are not backfilled"
    );
    var count = await context.BankTransactions.CountAsync();
    await service.RunOnceAsync(default);
    Check(
        await context.BankTransactions.CountAsync() == count,
        "Repeated processing never duplicates bank entries"
    );
    var originalAmount = await context.Database.SqlQuery<decimal>($"SELECT Amount AS Value FROM purchases.PaymentsMade WHERE Id=1").SingleAsync();
    Check(originalAmount == 10, "Original payment amount remains unchanged");
    var indiaNet = await context.BankTransactions.Where(row => row.BankAccountId == india.Id && row.Status == "Posted").SumAsync(row => row.Direction == BankTransactionDirection.MoneyIn ? row.Amount : -row.Amount);
    Check(
        indiaNet == -38,
        "Bank deduction includes recorded expenses and excludes cash and uncleared cheque"
    );
    // Close a period with no lines to exercise the automatic draft fallback.
    context.BankReconciliations.Add(new BankReconciliation { RequestId = Guid.NewGuid(), BankAccountId = india.Id, CompanyId = india.CompanyId, Currency = "INR", CurrencyDecimalPlaces = 2, PeriodStart = new DateOnly(2026, 10, 1), PeriodEnd = new DateOnly(2026, 10, 22), Status = "Completed", CompletedDate = now });
    await context.SaveChangesAsync();
    context.ChangeTracker.Clear();
    var closedExpenseRequest = Guid.NewGuid();
    await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO expenses.Expenses (Id,RequestId,CompanyId,BankAccountId,Supplier,Currency,Amount,Reference,Date,CreatedDate,ModifiedDate,Status) VALUES(3,{closedExpenseRequest},{india.CompanyId},{india.Id},'Closed period expense','INR',5,'EXP-CLOSED','2026-10-22',{now},NULL,'Recorded')");
    await Made(10, "Turbhe", "INR", 11, date: new DateOnly(2026, 10, 22));
    await service.RunOnceAsync(default);
    Check(
        (await Entry("Made", 10)).Status == "Draft",
        "Closed period creates Draft without blocking original payment"
    );
    Check(
        (await Entry("Made", 10)).TransactionDate == new DateOnly(2026, 10, 22),
        "Original payment date is never moved to another day"
    );
    Check(
        (await Entry("Expense", 3)).Status == "Draft",
        "Expense in a completed reconciliation is kept as Draft for review"
    );
    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE purchases.PaymentsMade SET Status='Voided',VoidedDate={now} WHERE Id=1");
    await service.RunOnceAsync(default);
    var reversed = await Link("Made", 1);
    var reverseEntry = await context.BankTransactions.AsNoTracking().SingleAsync(row => row.Id == reversed.ReversalTransactionId);
    Check(
        reverseEntry.Direction == BankTransactionDirection.MoneyIn && reverseEntry.Amount == 10 && reverseEntry.ReversalOfTransactionId == outEntry.Id,
        "Vendor void adds one matching reversal"
    );
    Check(
        (await context.BankTransactions.AsNoTracking().SingleAsync(row => row.Id == outEntry.Id)).Status == "Posted",
        "Original bank history is preserved"
    );
    Check(
        (await Link("Made", 1)).AccountingState == "Reversed" &&
        accounting.PaymentMadeReversalCount == 1,
        "Voiding a posted vendor payment reverses its accounting once"
    );
    var reverseCount = await context.BankTransactions.CountAsync();
    await service.RunOnceAsync(default);
    Check(
        await context.BankTransactions.CountAsync() == reverseCount,
        "Repeated void processing does not reverse twice"
    );
    Check(
        accounting.PaymentMadeReversalCount == 1,
        "Repeated void processing does not reverse the journal twice"
    );
    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE purchases.PaymentsMade SET Status='Voided',VoidedDate={now} WHERE Id=5");
    clock.Advance(TimeSpan.FromMinutes(1));
    await service.RunOnceAsync(default);
    Check(
        (await Link("Made", 5)).AccountingState == "Reversed" &&
        accounting.PaymentMadeReversalCount == 2,
        "Voiding a cash payment reverses accounting without a bank entry"
    );
    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE expenses.Expenses SET Status='Voided',ModifiedDate={now} WHERE Id=1");
    await service.RunOnceAsync(default);
    var voidedExpense = await Link("Expense", 1);
    var expenseReversal = await context.BankTransactions.AsNoTracking().SingleAsync(row => row.Id == voidedExpense.ReversalTransactionId);
    Check(
        expenseReversal.Direction == BankTransactionDirection.MoneyIn && expenseReversal.Amount == expenseEntry.Amount && expenseReversal.ReversalOfTransactionId == expenseEntry.Id,
        "Voiding a recorded expense creates one matching reversal transaction"
    );
    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE purchases.PaymentsMade SET Status='Voided',VoidedDate={now} WHERE Id=6");
    await service.RunOnceAsync(default);
    Check((await Entry("Made", 6)).Status == "Cancelled", "Voiding an uncleared cheque cancels its draft");
    await Made(11, "Turbhe", "INR", 12);
    await service.ProcessAsync("Made", 11, default);
    context.ChangeTracker.Clear();
    Check((await Link("Made", 11)).AccountingState == "Posted", "New vendor payment has posted accounting");
    context.BankReconciliations.Add(new BankReconciliation { RequestId = Guid.NewGuid(), BankAccountId = india.Id, CompanyId = india.CompanyId, Currency = "INR", CurrencyDecimalPlaces = 2, PeriodStart = new DateOnly(2026, 10, 23), PeriodEnd = new DateOnly(2026, 10, 23), Status = "Completed", CompletedDate = now });
    await context.SaveChangesAsync();
    context.ChangeTracker.Clear();
    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE purchases.PaymentsMade SET Status='Voided',VoidedDate={now} WHERE Id=11");
    await service.ProcessAsync("Made", 11, default);
    context.ChangeTracker.Clear();
    var pendingReversal = await Link("Made", 11);
    Check(
        (await context.BankTransactions.AsNoTracking().SingleAsync(row => row.Id == pendingReversal.ReversalTransactionId)).Status == "Draft" &&
        pendingReversal.AccountingState == "NeedsReview" &&
        accounting.PaymentMadeReversalCount == 2,
        "Closed bank period holds accounting reversal until the bank reversal is posted"
    );
    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE banking.BankTransactions SET Status='Posted',PostedDate={now} WHERE Id={pendingReversal.ReversalTransactionId}");
    await service.ProcessAsync("Made", 11, default);
    context.ChangeTracker.Clear();
    Check(
        (await Link("Made", 11)).AccountingState == "Reversed" &&
        accounting.PaymentMadeReversalCount == 3,
        "Posting the reviewed bank reversal completes accounting reversal"
    );
    // Fixing the route and company mapping retries the same payment.
    settings.Value.Routes[1].Branches.Add("Unknown branch");
    await context.Database.ExecuteSqlRawAsync(
        "INSERT INTO amnikon.Branches VALUES ('Unknown branch', 20, 1)");
    await service.ProcessAsync("Made", 8, default);
    context.ChangeTracker.Clear();
    Check((await Link("Made", 8)).State == "Draft", "Repaired route retries safely and still respects the completed bank period");
    Console.WriteLine($"{checks} branch payment banking checks passed. No existing Finance data modified.");
}
finally
{
    SqlConnection.ClearAllPools();
    if (created && database.StartsWith("FinanceBranchBankingChecks_") && database.Length == "FinanceBranchBankingChecks_".Length + 32)
    {
        connection.InitialCatalog = "master";
        await using var master = new SqlConnection(connection.ConnectionString);
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]";
        await command.ExecuteNonQueryAsync();
    }
}

class CheckClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan duration)
    {
        _now += duration;
    }
}

class CheckAccountingService : IPaymentAccountingApiService
{
    public int PaymentMadeReversalCount { get; private set; }

    public Task<PaymentReceivedAccountingResultDto> PostPaymentReceivedAsync(
        PaymentReceivedAccountingPostingDto posting,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new PaymentReceivedAccountingResultDto
        {
            JournalEntryId = posting.PaymentId,
            Status = "Posted"
        });
    }

    public Task<PaymentMadeAccountingResultDto> PostPaymentMadeAsync(
        PaymentMadeAccountingPostingDto posting,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new PaymentMadeAccountingResultDto
        {
            JournalEntryId = posting.PaymentId,
            Status = "Posted"
        });
    }

    public Task<PaymentMadeAccountingResultDto> ReversePaymentMadeAsync(
        int paymentId,
        CancellationToken cancellationToken)
    {
        PaymentMadeReversalCount++;

        return Task.FromResult(new PaymentMadeAccountingResultDto
        {
            JournalEntryId = paymentId + 1000,
            Status = "Reversed"
        });
    }
}

class CheckExchangeRateService : IBankingExchangeRateService
{
    public Task<BankingExchangeRateDto> GetRateAsync(
        string baseCurrency,
        string quoteCurrency,
        DateOnly? date,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new BankingExchangeRateDto
        {
            BaseCurrency = baseCurrency,
            QuoteCurrency = quoteCurrency,
            Rate = 1m,
            RateDate = date ?? default
        });
    }
}
