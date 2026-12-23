using System.Data;
using System.Text.Json;
using AccountingService.API.Data;
using AccountingService.API.Models;
using AccountingService.API.Services;
using AccountingService.API.Repositories;
using AccountingService.API.DTOs;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SparkFinance.Auditing;

var config = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var selfTest = args.Contains("--self-test");
var connection = new SqlConnectionStringBuilder(selfTest ? await RepairSelfTest.CreateAsync() : config.GetConnectionString("DefaultConnection")) { ConnectTimeout = 10 };
if (!selfTest && connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("This repair is restricted to the reviewed SparkFinance records.");
}
await using var context = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection.ConnectionString).Options);
try
{
    var json = new JsonSerializerOptions { WriteIndented = true };
    async Task<object> Snapshot()
    {
        var journals = await context.JournalEntries.AsNoTracking().Where(row => row.CompanyId == 2 &&
            ((row.Source == JournalEntrySource.PurchaseBill && row.SourceDocumentId == "4") ||
             (row.Source == JournalEntrySource.VendorCredit && row.SourceDocumentId == "1") ||
             (row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "2")))
            .Select(row => new { row.Id, row.EntryNumber, row.EntryDate, row.Status, row.Source, row.SourceDocumentId, row.TotalDebit, row.TotalCredit,
                Lines = row.Lines.Select(line => new { line.AccountId, line.LineNumber, line.DebitAmount, line.CreditAmount, line.BaseDebitAmount, line.BaseCreditAmount }).ToList() })
            .ToListAsync();
        var billItems = await context.Database.SqlQuery<BillItemCheck>($"""
            SELECT Id,BillId,AccountCode,LineSubTotal,DiscountAmount,TaxAmount,LineTotal
            FROM purchases.BillItems WHERE BillId=4
            """).ToListAsync();
        var counts = await context.Database.SqlQuery<CountCheck>($"""
            SELECT (SELECT COUNT(*) FROM expenses.Expenses) AS Expenses,
                   (SELECT COUNT(*) FROM purchases.Bills) AS Bills,
                   (SELECT COUNT(*) FROM purchases.VendorCredits) AS Credits,
                   (SELECT COUNT(*) FROM sales.SalesInvoicePayments) AS CustomerPayments,
                   (SELECT COUNT(*) FROM banking.BankTransactions) AS BankTransactions
            """).SingleAsync();
        var cheques = await context.Database.SqlQuery<ChequeCheck>($"""
            SELECT p.Id,p.PaymentNumber,p.Amount,p.Status,t.Status AS BankStatus,l.AccountingJournalEntryId
            FROM sales.SalesInvoicePayments p JOIN banking.PaymentBankingLinks l ON l.Source='Received' AND l.SourcePaymentId=p.Id
            JOIN banking.BankTransactions t ON t.Id=l.BankTransactionId WHERE p.Id IN(3,8,9,10)
            """).ToListAsync();
        return new { Journals = journals, BillItems = billItems, Counts = counts, Cheques = cheques };
    }
    if (args.Contains("--verify"))
    {
        void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("FAIL: " + message);
            }
            Console.WriteLine("PASS: " + message);
        }
        var cutoff = new DateOnly(2026,12,18);
        var from = new DateOnly(2026,12,1);
        var reconciliation = await new ReconciliationReportService(context).GetAsync(2,cutoff,default);
        var chequeIds = new[] { 3,8,9,10 };
        Check(chequeIds.All(id => reconciliation.Checks.Single(row => row.Id == "posting-Customer payment-" + id).Status == "Pending"),
            "All four uncleared cheques are Pending, with no posted receipt journals.");
        var postingIds = new[] { "posting-Purchase bill-4", "posting-Vendor credit-1", "posting-Recorded expense-2" };
        Check(postingIds.All(id => reconciliation.Checks.Single(row => row.Id == id).Status == "Matched"),
            "The repaired bill, vendor credit and bank expense reconcile to their source totals.");
        var duplicateSources = await context.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM (
                SELECT Source,SourceDocumentId FROM accounting.JournalEntries
                WHERE CompanyId=2 AND SourceDocumentId IS NOT NULL
                GROUP BY Source,SourceDocumentId HAVING COUNT(*)>1
            ) d
            """).SingleAsync();
        Check(duplicateSources == 0,"No duplicate source journals exist for Turbhe.");
        var statements = await new FinancialReportService(context).GetAsync(2,from,cutoff,default);
        var trial = await new TrialBalanceService(new TrialBalanceRepository(context)).GetAsync(
            new TrialBalanceQueryDto { CompanyId=2,AsAtDate=cutoff,PageSize=100 },default);
        Check(trial.IsBalanced && trial.Difference == 0 && statements.BalanceDifference == 0,
            "Trial Balance and Balance Sheet remain balanced after the repairs.");
        var generalAmount = statements.ExpenseAccounts.Single(row => row.Code == "5290").Amount;
        Check(generalAmount == 22500,"General Expenses net is INR 22,500 (20,000 + 500 + 3,000 - 1,000).");
        var gst = await new TaxReportService(context).GetAsync(2,from,cutoff,default);
        Check(gst.Accounts.Single(row => row.SystemKey == "INPUT_CGST").PeriodDebit == 270 &&
            gst.Accounts.Single(row => row.SystemKey == "INPUT_SGST").PeriodDebit == 270,
            "GST report includes the bill's INR 270 CGST and INR 270 SGST exactly once.");
        var ledger = await new GeneralLedgerService(new GeneralLedgerRepository(context)).GetAsync(
            new GeneralLedgerQueryDto { CompanyId=2,AccountId=381,FromDate=from,ToDate=cutoff,PageSize=100 },default);
        Check(ledger.Data.Count(row => row.EntryNumber == "PB-REPAIR-4" && row.BaseDebit == 3000) == 1 &&
            ledger.Data.Count(row => row.EntryNumber == "VC-REPAIR-1" && row.BaseCredit == 1000) == 1 &&
            ledger.Data.Count(row => row.EntryNumber == "EXP-BANK-2" && row.BaseDebit == 500) == 1,
            "The General Ledger displays each repaired movement exactly once, including vendor-credit source support.");
        var before = JsonDocument.Parse(await File.ReadAllTextAsync("tmp/code-review/seven-record-repair/before.json"));
        var snapshot = await Snapshot();
        var verifiedSnapshot = JsonSerializer.SerializeToElement(snapshot,json);
        Check(before.RootElement.GetProperty("Counts").EnumerateObject().All(row => row.Value.GetInt32() == verifiedSnapshot.GetProperty("Counts").GetProperty(row.Name).GetInt32()),
            "Original expense, bill, credit, receipt and bank transaction counts are unchanged.");
        Check(verifiedSnapshot.GetProperty("Cheques").EnumerateArray().All(row => row.GetProperty("BankStatus").GetString() == "Draft" && row.GetProperty("AccountingJournalEntryId").ValueKind == JsonValueKind.Null),
            "Cheque bank entries remain Draft; no payment is falsely marked cleared.");
        var results = new { GeneralExpenses=generalAmount,trial.IsBalanced,trial.Difference,statements.BalanceDifference,
            RepairedChecks=reconciliation.Checks.Where(row => postingIds.Contains(row.Id) || chequeIds.Any(id => row.Id == "posting-Customer payment-"+id)).ToList(),
            RemainingIssues=reconciliation.Checks.Where(row => row.Status == "Issue").ToList(),
            RemainingReviews=reconciliation.Checks.Where(row => row.Status == "Review").ToList(),
            Snapshot=snapshot };
        await File.WriteAllTextAsync("tmp/code-review/seven-record-repair/verification.json",JsonSerializer.Serialize(results,json));
        Console.WriteLine("Remaining reconciliation issues: " + reconciliation.Checks.Count(row => row.Status == "Issue"));
        Console.WriteLine("Remaining reconciliation reviews: " + reconciliation.Checks.Count(row => row.Status == "Review"));
        return;
    }
    if (!args.Contains("--apply") && !selfTest)
    {
        Console.WriteLine(JsonSerializer.Serialize(await Snapshot(), json));
        return;
    }
    var output = Path.Combine(Directory.GetCurrentDirectory(), "tmp", "code-review", selfTest ? "seven-record-repair-selftest" : "seven-record-repair");
    Directory.CreateDirectory(output);
    var beforePath = Path.Combine(output, "before.json");
    if (!File.Exists(beforePath))
    {
        await File.WriteAllTextAsync(beforePath, JsonSerializer.Serialize(await Snapshot(), json));
    }
    await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    await context.Database.ExecuteSqlInterpolatedAsync($"""
        DECLARE @lock int;
        EXEC @lock=sys.sp_getapplock @Resource='Finance.MissingPostingRepair.20261218',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
        IF @lock<0 THROW 51000,'Posting repair is busy.',1;
        EXEC @lock=sys.sp_getapplock @Resource='Finance.AutomaticPayment.Expense.2',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
        IF @lock<0 THROW 51000,'Expense posting is busy.',1;
        """);
    var bill = await context.Database.SqlQuery<BillCheck>($"""
        SELECT Id,BillNumber,VendorId,Branch,Currency,BillDate,GrandTotal,TaxTotal,TaxTreatment,Status
        FROM purchases.Bills WITH(UPDLOCK,HOLDLOCK) WHERE Id=4
        """).SingleAsync();
    var credit = await context.Database.SqlQuery<CreditCheck>($"""
        SELECT Id,VendorCreditNumber,VendorId,Branch,Currency,CreditDate,GrandTotal,TaxTotal,Status
        FROM purchases.VendorCredits WITH(UPDLOCK,HOLDLOCK) WHERE Id=1
        """).SingleAsync();
    var expense = await context.Database.SqlQuery<ExpenseCheck>($"""
        SELECT e.Id,e.CompanyId,e.Amount,e.Currency,e.Date,e.Status,e.Reference,t.Id AS BankTransactionId,
            t.Status AS BankStatus,t.Direction,t.Amount AS BankAmount,t.Currency AS BankCurrency,
            t.CompanyId AS BankCompanyId,b.AccountingAccountId
        FROM expenses.Expenses e WITH(UPDLOCK,HOLDLOCK)
        JOIN banking.PaymentBankingLinks l WITH(UPDLOCK,HOLDLOCK) ON l.Source='Expense' AND l.SourcePaymentId=e.Id
        JOIN banking.BankTransactions t ON t.Id=l.BankTransactionId
        JOIN expenses.BankAccounts b ON b.Id=t.BankAccountId
        WHERE e.Id=2
        """).SingleAsync();
    if (bill.BillNumber != "BILL-02-2026-000003" || bill.Status != "Issued" || bill.Branch != "Turbhe" || bill.Currency != "INR" || bill.GrandTotal != 3540 || bill.TaxTotal != 540 || bill.TaxTreatment != "IndiaCgstSgst" ||
        credit.VendorCreditNumber != "VCN-02-2026-000001" || credit.Status != "Issued" || credit.Branch != "Turbhe" || credit.Currency != "INR" || credit.GrandTotal != 1000 || credit.TaxTotal != 0 || credit.VendorId != bill.VendorId ||
        expense.CompanyId != 2 || expense.Amount != 500 || expense.Currency != "INR" || expense.Status != "Recorded" || expense.BankTransactionId != 190 ||
        expense.BankStatus != "Posted" || expense.Direction != 2 || expense.BankAmount != 500 || expense.BankCurrency != "INR" || expense.BankCompanyId != 2 || expense.AccountingAccountId != 378)
    {
        throw new InvalidOperationException("A source record no longer matches the reviewed repair. No changes committed.");
    }
    var items = await context.Database.SqlQuery<BillItemCheck>($"""
        SELECT Id,BillId,AccountCode,LineSubTotal,DiscountAmount,TaxAmount,LineTotal FROM purchases.BillItems WHERE BillId=4
        """).ToListAsync();
    if (items.Count != 1 || items[0].LineSubTotal-items[0].DiscountAmount != 3000 || items[0].TaxAmount != 540 ||
        (items[0].AccountCode != "1140" && items[0].AccountCode != "5290"))
    {
        throw new InvalidOperationException("Bill line no longer matches the approved account correction.");
    }
    var accounts = await context.Accounts.AsNoTracking().Where(row => row.CompanyId == 2 &&
        (row.Code == "5290" || row.SystemKey == "INPUT_CGST" || row.SystemKey == "INPUT_SGST" || row.SystemKey == "ACCOUNTS_PAYABLE" || row.Id == 378)).ToListAsync();
    Account AccountByKey(string key) => accounts.Single(row => row.SystemKey == key);
    var general = accounts.Single(row => row.Code == "5290");
    var cgst = AccountByKey("INPUT_CGST");
    var sgst = AccountByKey("INPUT_SGST");
    var payable = AccountByKey("ACCOUNTS_PAYABLE");
    var bank = accounts.Single(row => row.Id == 378);
    if (accounts.Any(row => !row.IsActive || !row.IsPostingAccount) || general.Type != AccountType.Expense || bank.Type != AccountType.Asset || payable.Type != AccountType.Liability || cgst.Type != AccountType.Asset || sgst.Type != AccountType.Asset)
    {
        throw new InvalidOperationException("A required posting account is unavailable or has the wrong type.");
    }
    var now = DateTime.UtcNow;
    async Task<JournalEntry> Post(JournalEntrySource source, string sourceId, string entryNumber, string reference, DateOnly date, decimal total,
        (Account Account, decimal Debit, decimal Credit)[] posting, string? counterpartyType = null, string? counterpartyId = null)
    {
        var existing = await context.JournalEntries.Include(row => row.Lines).SingleOrDefaultAsync(row => row.CompanyId == 2 && row.Source == source && row.SourceDocumentId == sourceId);
        if (existing != null)
        {
            if (existing.Status != JournalEntryStatus.Posted || existing.TotalDebit != total || existing.TotalCredit != total || existing.Lines.Count != posting.Length ||
                posting.Any(expected => existing.Lines.Count(line => line.AccountId == expected.Account.Id && line.DebitAmount == expected.Debit && line.CreditAmount == expected.Credit && line.BaseDebitAmount == expected.Debit && line.BaseCreditAmount == expected.Credit) != 1))
            {
                throw new InvalidOperationException("An existing source journal differs from the approved repair; refusing to add a duplicate.");
            }
            Console.WriteLine("Reused existing journal: " + existing.EntryNumber);
            return existing;
        }
        if (posting.Sum(line => line.Debit) != total || posting.Sum(line => line.Credit) != total)
        {
            throw new InvalidOperationException("The proposed journal is not balanced.");
        }
        var journal = new JournalEntry
        {
            CompanyId = 2, EntryNumber = entryNumber, EntryDate = date, Branch = "Turbhe", Currency = "INR", ExchangeRate = 1,
            Narration = "Repair missing source posting: " + reference, Reference = reference, Source = source, SourceDocumentId = sourceId,
            SourceDocumentNumber = reference, Status = JournalEntryStatus.Posted, TotalDebit = total, TotalCredit = total, CreatedDate = now, PostedDate = now,
            Lines = posting.Select((line,index) => new JournalEntryLine
            {
                CompanyId = 2, LineNumber = index+1, AccountId = line.Account.Id, Description = reference,
                DebitAmount = line.Debit, CreditAmount = line.Credit, BaseDebitAmount = line.Debit, BaseCreditAmount = line.Credit,
                CounterpartyType = counterpartyType, CounterpartyId = counterpartyId
            }).ToList()
        };
        context.JournalEntries.Add(journal);
        await context.SaveChangesAsync();
        await FinanceAudit.WriteAsync(context, "SourcePostingRepair", source + ":" + sourceId, "Created", null,
            new Dictionary<string,object?> { ["CompanyId"] = 2, ["JournalEntryId"] = journal.Id, ["Reference"] = reference, ["Amount"] = total, ["Currency"] = "INR", ["Status"] = "Posted" }, default);
        Console.WriteLine("Created journal: " + journal.EntryNumber);
        return journal;
    }
    await Post(JournalEntrySource.PurchaseBill,"4","PB-REPAIR-4",bill.BillNumber,bill.BillDate,3540,
        [(general,3000,0),(cgst,270,0),(sgst,270,0),(payable,0,3540)],"Vendor",bill.VendorId.ToString());
    await Post(JournalEntrySource.VendorCredit,"1","VC-REPAIR-1",credit.VendorCreditNumber,credit.CreditDate,1000,
        [(payable,1000,0),(general,0,1000)],"Vendor",credit.VendorId.ToString());
    var expenseJournal = await Post(JournalEntrySource.Expense,"2","EXP-BANK-2",expense.Reference,expense.Date,500,
        [(general,500,0),(bank,0,500)]);
    if (items[0].AccountCode != "5290")
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE purchases.BillItems SET AccountCode='5290' WHERE Id={items[0].Id} AND BillId=4 AND AccountCode='1140'; UPDATE purchases.Bills SET ModifiedDate={now} WHERE Id=4;");
        await FinanceAudit.WriteAsync(context,"BillItem",items[0].Id.ToString(),"Updated",
            new Dictionary<string,object?> { ["AccountCode"] = "1140" },new Dictionary<string,object?> { ["AccountCode"] = "5290" },default);
    }
    await context.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE banking.PaymentBankingLinks SET AccountingJournalEntryId={expenseJournal.Id},AccountingState='Posted',AccountingMessage='',UpdatedAtUtc={now}
        WHERE Source='Expense' AND SourcePaymentId=2
        """);
    if (selfTest)
    {
        await Post(JournalEntrySource.PurchaseBill,"4","PB-REPAIR-4",bill.BillNumber,bill.BillDate,3540,
            [(general,3000,0),(cgst,270,0),(sgst,270,0),(payable,0,3540)],"Vendor",bill.VendorId.ToString());
        await Post(JournalEntrySource.VendorCredit,"1","VC-REPAIR-1",credit.VendorCreditNumber,credit.CreditDate,1000,
            [(payable,1000,0),(general,0,1000)],"Vendor",credit.VendorId.ToString());
        await Post(JournalEntrySource.Expense,"2","EXP-BANK-2",expense.Reference,expense.Date,500,
            [(general,500,0),(bank,0,500)]);
        if (await context.JournalEntries.CountAsync() != 3 ||
            await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync() != 5 ||
            await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions WHERE Status='Draft'").SingleAsync() != 4)
        {
            throw new InvalidOperationException("Self-test detected duplicate journals or changed cheque/bank records.");
        }
        Console.WriteLine("PASS: Repeated repairs create exactly three balanced journals, with no new bank entries and four cheques still Draft.");
    }
    await transaction.CommitAsync();
    context.ChangeTracker.Clear();
    var after = JsonSerializer.Serialize(await Snapshot(), json);
    await File.WriteAllTextAsync(Path.Combine(output,"after.json"),after);
    Console.WriteLine(after);
}
finally
{
    if (selfTest)
    {
        await context.Database.EnsureDeletedAsync();
    }
}

public sealed class BillCheck
{
    public int Id { get; set; }
    public string BillNumber { get; set; } = "";
    public Guid VendorId { get; set; }
    public string Branch { get; set; } = "";
    public string Currency { get; set; } = "";
    public DateOnly BillDate { get; set; }
    public decimal GrandTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public string TaxTreatment { get; set; } = "";
    public string Status { get; set; } = "";
}
public sealed class CreditCheck
{
    public int Id { get; set; }
    public string VendorCreditNumber { get; set; } = "";
    public Guid VendorId { get; set; }
    public string Branch { get; set; } = "";
    public string Currency { get; set; } = "";
    public DateOnly CreditDate { get; set; }
    public decimal GrandTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public string Status { get; set; } = "";
}
public sealed class ExpenseCheck
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public DateOnly Date { get; set; }
    public string Status { get; set; } = "";
    public string Reference { get; set; } = "";
    public int BankTransactionId { get; set; }
    public string BankStatus { get; set; } = "";
    public int Direction { get; set; }
    public decimal BankAmount { get; set; }
    public string BankCurrency { get; set; } = "";
    public int BankCompanyId { get; set; }
    public int? AccountingAccountId { get; set; }
}
public sealed class BillItemCheck
{
    public int Id { get; set; }
    public int BillId { get; set; }
    public string AccountCode { get; set; } = "";
    public decimal LineSubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal LineTotal { get; set; }
}
public sealed class CountCheck
{
    public int Expenses { get; set; }
    public int Bills { get; set; }
    public int Credits { get; set; }
    public int CustomerPayments { get; set; }
    public int BankTransactions { get; set; }
}
public sealed class ChequeCheck
{
    public int Id { get; set; }
    public string PaymentNumber { get; set; } = "";
    public decimal Amount { get; set; }
    public string Status { get; set; } = "";
    public string BankStatus { get; set; } = "";
    public int? AccountingJournalEntryId { get; set; }
}
