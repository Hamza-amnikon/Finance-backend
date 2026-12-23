using System.Reflection;
using System.Text.RegularExpressions;
using AccountingService.API.Data;
using AccountingService.API.Models;
using BankingService.API.Data;
using BankingService.API.Models;
using BankingService.API.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class CashExpenseChecks
{
    public static async Task RunAsync()
    {
        var database = "FinanceCashExpenseChecks_" + Guid.NewGuid().ToString("N");
        var connection = "Server=(localdb)\\MSSQLLocalDB;Database=" + database + ";Trusted_Connection=True;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<BankingDbContext>().UseSqlServer(connection).Options;
        await using var context = new BankingDbContext(options);
        var created = false;
        try
        {
            created = await context.Database.EnsureCreatedAsync();
            if (!created)
            {
                throw new Exception("Refusing to reuse an existing test database.");
            }
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA amnikon");
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TABLE expenses.Companies (Id int PRIMARY KEY,Name nvarchar(160),Country nvarchar(2),Currency nvarchar(3));
                INSERT INTO expenses.Companies VALUES (1,'Test','IN','INR'),(2,'Other','IN','INR');
                CREATE TABLE amnikon.Branches (Name nvarchar(100),AccountingCompanyId int,IsActive bit);
                INSERT INTO amnikon.Branches VALUES ('Turbhe',1,1);
                CREATE TABLE expenses.Expenses (
                    Id int PRIMARY KEY,RequestId uniqueidentifier,CompanyId int,BankAccountId int NULL,
                    Supplier nvarchar(160),Currency nvarchar(3),Amount decimal(18,4),Reference nvarchar(160),
                    Date date,CreatedDate datetime2,ModifiedDate datetime2,Status nvarchar(20),PaymentMode nvarchar(50),
                    Category nvarchar(80),Rate decimal(18,6),RateBaseCurrency nvarchar(3),RateQuoteCurrency nvarchar(3));
                """);
            await using var accounting = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection).Options);
            foreach (var batch in Regex.Split(accounting.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await context.Database.ExecuteSqlRawAsync(batch);
                }
            }
            var cash = new Account { CompanyId = 1, Code = "1110", Name = "Cash on Hand", Type = AccountType.Asset, NormalBalance = AccountNormalBalance.Debit, SystemKey = "CASH_ON_HAND", IsSystemAccount = true };
            accounting.Accounts.Add(cash);
            await accounting.SaveChangesAsync();
            var bank = new BankAccount { CompanyId = 1, Name = "Test bank", Currency = "INR", CurrencyDecimalPlaces = 2, OpeningBalanceDate = new DateOnly(2026, 1, 1) };
            context.BankAccounts.Add(bank);
            await context.SaveChangesAsync();
            var now = DateTime.UtcNow;
            var today = DateOnly.FromDateTime(now);
            async Task Seed(int id, int company = 1)
            {
                var request = Guid.NewGuid();
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO expenses.Expenses VALUES
                    ({id},{request},{company},{bank.Id},'Test supplier','INR',20000,'TEST',{today},{now},{now},'Recorded','Cash','Milk',1,'INR','INR')
                    """);
            }
            PaymentBankingService Worker(BankingDbContext db)
            {
                return new PaymentBankingService(db, Options.Create(new PaymentBankingOptions { CashModes = ["Cash"], DraftModes = ["Cheque"], PostedModes = ["NEFT/RTGS/IMPS"] }),
                    DispatchProxy.Create<IPaymentAccountingApiService, RejectCalls>(),
                    DispatchProxy.Create<IBankingExchangeRateService, RejectCalls>(), TimeProvider.System,
                    NullLogger<PaymentBankingService>.Instance);
            }
            async Task Process(int id, bool repair = false)
            {
                context.ChangeTracker.Clear();
                await Worker(context).ProcessAsync("Expense", id, default, repair);
                context.ChangeTracker.Clear();
                accounting.ChangeTracker.Clear();
            }
            await Seed(1);
            await Process(1);
            await Process(1);
            var first = await accounting.JournalEntries.Include(row => row.Lines).SingleAsync();
            Check(first.Source == JournalEntrySource.Expense && first.SourceDocumentId == "1" && first.Status == JournalEntryStatus.Posted &&
                first.TotalCredit == 20000 && first.Lines.Single(row => row.AccountId == cash.Id).CreditAmount == 20000 &&
                first.Lines.Sum(row => row.DebitAmount) == first.Lines.Sum(row => row.CreditAmount), "Cash expense posts one balanced journal and credits Cash on Hand exactly once");
            Check(await context.BankTransactions.CountAsync() == 0, "Cash expense creates no bank transaction despite saved bank metadata");
            Check((await context.PaymentBankingLinks.SingleAsync()).AccountingJournalEntryId == first.Id, "Payment-sync link records the cash journal");

            await Seed(2);
            await using (var other = new BankingDbContext(options))
            {
                await Task.WhenAll(Worker(context).ProcessAsync("Expense", 2, default), Worker(other).ProcessAsync("Expense", 2, default));
            }
            Check(await accounting.JournalEntries.CountAsync(row => row.SourceDocumentId == "2") == 1, "Concurrent workers cannot duplicate the cash expense journal");

            await Seed(3);
            var original = new BankTransaction { RequestId = Guid.NewGuid(), RequestFingerprint = "LegacyCash", BankAccountId = bank.Id, CompanyId = 1, TransactionDate = today, Direction = BankTransactionDirection.MoneyOut, Amount = 20000, Currency = "INR", CurrencyDecimalPlaces = 2, Status = "Posted", PostedDate = now };
            context.BankTransactions.Add(original);
            await context.SaveChangesAsync();
            var requestId = await context.Database.SqlQuery<Guid>($"SELECT RequestId AS Value FROM expenses.Expenses WHERE Id=3").SingleAsync();
            context.PaymentBankingLinks.Add(new PaymentBankingLink { Source = "Expense", SourcePaymentId = 3, SourceRequestId = requestId, PaymentNumber = "EXP-3", Currency = "INR", Amount = 20000, BankTransactionId = original.Id, State = "Posted" });
            await context.SaveChangesAsync();
            await Process(3);
            Check(!await accounting.JournalEntries.AnyAsync(row => row.SourceDocumentId == "3"), "Existing bank withdrawal requires explicit correction before cash posting");
            await Process(3, true);
            await Process(3, true);
            Check((await context.PaymentBankingLinks.SingleAsync(row => row.SourcePaymentId == 3)).State == "Reversed",
                "Corrected bank link stays reversed so older workers stop tracking it");
            var reversals = await context.BankTransactions.Where(row => row.ReversalOfTransactionId == original.Id).ToListAsync();
            Check(reversals.Count == 1 && reversals[0].Amount == original.Amount && reversals[0].Direction == BankTransactionDirection.MoneyIn,
                "Legacy cash correction reverses the bank withdrawal once and retains its original entry");
            Check(await accounting.JournalEntries.CountAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "3") == 1 &&
                await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM expenses.Expenses WHERE Id=3 AND Amount=20000 AND Status='Recorded'").SingleAsync() == 1,
                "EXP-3-style repair posts one cash journal without changing or duplicating the expense");

            await Seed(5);
            var rollbackBank = new BankTransaction { RequestId = Guid.NewGuid(), RequestFingerprint = "RollbackCash", BankAccountId = bank.Id, CompanyId = 1, TransactionDate = today, Direction = BankTransactionDirection.MoneyOut, Amount = 20000, Currency = "INR", CurrencyDecimalPlaces = 2, Status = "Posted", PostedDate = now };
            context.BankTransactions.Add(rollbackBank);
            await context.SaveChangesAsync();
            var rollbackRequest = await context.Database.SqlQuery<Guid>($"SELECT RequestId AS Value FROM expenses.Expenses WHERE Id=5").SingleAsync();
            context.PaymentBankingLinks.Add(new PaymentBankingLink { Source = "Expense", SourcePaymentId = 5, SourceRequestId = rollbackRequest, PaymentNumber = "EXP-5", Currency = "INR", Amount = 20000, BankTransactionId = rollbackBank.Id, State = "Posted" });
            await context.SaveChangesAsync();
            await accounting.Accounts.Where(row => row.Id == cash.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsActive, false));
            try
            {
                await Process(5, true);
                throw new Exception("Invalid cash setup was accepted after the bank reversal.");
            }
            catch (System.ComponentModel.DataAnnotations.ValidationException)
            {
                context.ChangeTracker.Clear();
                Check(!await context.BankTransactions.AnyAsync(row => row.ReversalOfTransactionId == rollbackBank.Id) &&
                    !await accounting.JournalEntries.AnyAsync(row => row.SourceDocumentId == "5"),
                    "Cash journal failure rolls back the bank correction in the same transaction");
            }
            await accounting.Accounts.Where(row => row.Id == cash.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsActive, true));
            context.BankReconciliations.Add(new BankReconciliation { RequestId = Guid.NewGuid(), BankAccountId = bank.Id, CompanyId = 1, Currency = "INR", CurrencyDecimalPlaces = 2, PeriodStart = today, PeriodEnd = today, Status = "Completed", CompletedDate = now });
            await context.SaveChangesAsync();
            try
            {
                await Process(5, true);
                throw new Exception("A correction in a closed bank period was accepted.");
            }
            catch (System.ComponentModel.DataAnnotations.ValidationException)
            {
                context.ChangeTracker.Clear();
                Check(!await context.BankTransactions.AnyAsync(row => row.ReversalOfTransactionId == rollbackBank.Id),
                    "Completed bank reconciliation blocks an automatic bank correction");
            }

            await CashExpenseBankingProtection.InstallAsync(context, default);
            await Seed(6);
            var bankCount = await context.BankTransactions.CountAsync();
            await using (var staleTransaction = await context.Database.BeginTransactionAsync())
            {
                try
                {
                    var staleBank = new BankTransaction { RequestId = Guid.NewGuid(), RequestFingerprint = "StaleWorkerCash", BankAccountId = bank.Id, CompanyId = 1, TransactionDate = today, Direction = BankTransactionDirection.MoneyOut, Amount = 20000, Currency = "INR", CurrencyDecimalPlaces = 2, Status = "Posted", PostedDate = now };
                    context.BankTransactions.Add(staleBank);
                    await context.SaveChangesAsync();
                    var staleRequest = await context.Database.SqlQuery<Guid>($"SELECT RequestId AS Value FROM expenses.Expenses WHERE Id=6").SingleAsync();
                    context.PaymentBankingLinks.Add(new PaymentBankingLink { Source = "Expense", SourcePaymentId = 6, SourceRequestId = staleRequest, PaymentNumber = "EXP-6", Currency = "INR", Amount = 20000, BankTransactionId = staleBank.Id, State = "Posted" });
                    await context.SaveChangesAsync();
                    throw new Exception("An older worker was allowed to create a cash bank withdrawal.");
                }
                catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 547 })
                {
                    await staleTransaction.RollbackAsync();
                }
            }
            context.ChangeTracker.Clear();
            Check(await context.BankTransactions.CountAsync() == bankCount && !await context.PaymentBankingLinks.AnyAsync(row => row.SourcePaymentId == 6),
                "Database protection rolls back a stale worker's cash bank transaction and link together");
            await Process(6);
            Check(await accounting.JournalEntries.CountAsync(row => row.SourceDocumentId == "6") == 1 &&
                (await context.PaymentBankingLinks.SingleAsync(row => row.SourcePaymentId == 6)).State == "NoBank",
                "Updated worker posts cash correctly with database protection enabled");
            try
            {
                await context.Database.ExecuteSqlRawAsync("UPDATE banking.PaymentBankingLinks SET State='Posted' WHERE Source='Expense' AND SourcePaymentId=3");
                throw new Exception("An older worker was allowed to reset a corrected bank route.");
            }
            catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number == 547)
            {
                Check(true, "Database protection prevents resetting the corrected cash expense to a bank posting");
            }

            await context.Database.ExecuteSqlRawAsync("UPDATE expenses.Expenses SET Status='Voided' WHERE Id=1");
            await Process(1);
            await Process(1);
            Check(await accounting.JournalEntries.CountAsync(row => row.ReversalOfJournalEntryId == first.Id) == 1 &&
                (await accounting.JournalEntries.SingleAsync(row => row.Id == first.Id)).Status == JournalEntryStatus.Reversed,
                "Voiding a cash expense reverses its journal once");

            await Seed(4, 2);
            try
            {
                await Process(4);
                throw new Exception("Missing cash account was accepted.");
            }
            catch (System.ComponentModel.DataAnnotations.ValidationException)
            {
                context.ChangeTracker.Clear();
                Check(!await context.PaymentBankingLinks.AnyAsync(row => row.SourcePaymentId == 4) &&
                    !await accounting.JournalEntries.AnyAsync(row => row.CompanyId == 2), "Missing cash setup rolls back instead of creating an incomplete posting");
            }

            // New funding is posted once through the original expense; tracker usage never posts.
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE expenses.Expenses ADD IsPettyCashFunding bit NOT NULL DEFAULT 0");
            await context.BankReconciliations.ExecuteDeleteAsync();
            var bankLedger = new Account { CompanyId = 1, Code = "1121", Name = "Funding bank", Type = AccountType.Asset, NormalBalance = AccountNormalBalance.Debit };
            accounting.Accounts.Add(bankLedger);
            await accounting.SaveChangesAsync();
            await context.BankAccounts.Where(row => row.Id == bank.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.AccountingAccountId, bankLedger.Id));
            async Task SeedFunding(int id, string mode, bool flagged = true)
            {
                var requestId = Guid.NewGuid();
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT expenses.Expenses(Id,RequestId,CompanyId,BankAccountId,Supplier,Currency,Amount,Reference,Date,CreatedDate,ModifiedDate,Status,PaymentMode,Category,Rate,RateBaseCurrency,RateQuoteCurrency,IsPettyCashFunding)
                    VALUES({id},{requestId},1,{bank.Id},'Custodian','INR',1000,'Funding',{today},{now},{now},'Recorded',{mode},'Cash On Hand',1,'INR','INR',{flagged})
                    """);
            }
            await SeedFunding(20, "NEFT/RTGS/IMPS");
            await Process(20);
            await Process(20);
            var funding = await accounting.JournalEntries.Include(row => row.Lines).SingleAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "20");
            Check(funding.Branch == "Turbhe" && funding.TotalDebit == 1000 && funding.TotalCredit == 1000 &&
                funding.Lines.Single(row => row.AccountId == bankLedger.Id).CreditAmount == 1000,
                "Bank-paid petty cash funding posts one balanced expense journal in the company branch");
            var fundingLink = await context.PaymentBankingLinks.SingleAsync(row => row.Source == "Expense" && row.SourcePaymentId == 20);
            Check(await context.BankTransactions.CountAsync(row => row.Id == fundingLink.BankTransactionId) == 1 &&
                await accounting.JournalEntries.CountAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "20") == 1,
                "Retrying funding creates neither another bank withdrawal nor another journal");
            await context.Database.ExecuteSqlRawAsync("UPDATE expenses.Expenses SET Status='Voided' WHERE Id=20");
            await Process(20);
            await Process(20);
            Check(await accounting.JournalEntries.CountAsync(row => row.ReversalOfJournalEntryId == funding.Id) == 1 &&
                (await context.PaymentBankingLinks.SingleAsync(row => row.SourcePaymentId == 20)).AccountingState == "Reversed",
                "Voiding funding reverses the original journal exactly once");
            await SeedFunding(21, "Cheque");
            await Process(21);
            Check(!await accounting.JournalEntries.AnyAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "21"),
                "Uncleared cheque funding does not create a posted bank journal");
            var chequeLink = await context.PaymentBankingLinks.SingleAsync(row => row.SourcePaymentId == 21);
            await context.BankTransactions.Where(row => row.Id == chequeLink.BankTransactionId).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, "Posted").SetProperty(row => row.PostedDate, now));
            await Process(21);
            await Process(21);
            Check(await accounting.JournalEntries.CountAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "21") == 1,
                "Cleared cheque funding posts once on synchronization");
            await SeedFunding(22, "NEFT/RTGS/IMPS", flagged: false);
            await Process(22);
            Check(!await accounting.JournalEntries.AnyAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "22"),
                "Funding posting does not change ordinary expense behavior");

            var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
            var existingJournalCount = await accounting.JournalEntries.CountAsync();
            var existingBankCount = await context.BankTransactions.CountAsync();
            await SeedFunding(23, "Cash");
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE expenses.Expenses SET Amount=10000,Date={nextMonth} WHERE Id=23");
            await Process(23);
            await Process(23);
            var cashTopUp = await accounting.JournalEntries.Include(row => row.Lines)
                .SingleAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "23");
            Check(cashTopUp.EntryDate == nextMonth && cashTopUp.TotalDebit == 10000 && cashTopUp.TotalCredit == 10000 &&
                cashTopUp.Lines.Single(row => row.AccountId == cash.Id).CreditAmount == 10000 &&
                await accounting.JournalEntries.CountAsync() == existingJournalCount + 1 &&
                await context.BankTransactions.CountAsync() == existingBankCount,
                "Next month cash funding of INR 10,000 posts its original journal once, with no duplicate or bank withdrawal");
            await SeedFunding(24, "NEFT/RTGS/IMPS");
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE expenses.Expenses SET Amount=10000,Date={nextMonth} WHERE Id=24");
            await Process(24);
            await Process(24);
            Check(await accounting.JournalEntries.CountAsync() == existingJournalCount + 2 &&
                await context.BankTransactions.CountAsync() == existingBankCount + 1 &&
                await accounting.JournalEntries.CountAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "24" && row.TotalDebit == 10000) == 1,
                "Next month bank funding of INR 10,000 posts once even when processing is retried");

            var journalsBeforeCashOnly = await accounting.JournalEntries.CountAsync();
            var banksBeforeCashOnly = await context.BankTransactions.CountAsync();
            await SeedFunding(25, "Cash");
            await context.Database.ExecuteSqlRawAsync("UPDATE expenses.Expenses SET BankAccountId=NULL WHERE Id=25");
            await Process(25);
            await Process(25);
            var cashOnly = await accounting.JournalEntries.Include(row => row.Lines)
                .SingleAsync(row => row.Source == JournalEntrySource.Expense && row.SourceDocumentId == "25");
            Check(cashOnly.Lines.Single(row => row.AccountId == cash.Id).CreditAmount == 1000 &&
                await accounting.JournalEntries.CountAsync() == journalsBeforeCashOnly + 1 &&
                await context.BankTransactions.CountAsync() == banksBeforeCashOnly,
                "Cash expense without any bank selection posts once to Cash on Hand and creates no bank movement");
        }
        finally
        {
            if (created)
            {
                await context.Database.EnsureDeletedAsync();
            }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception("FAILED: " + message);
        }
        Console.WriteLine("PASS: " + message);
    }

    public class RejectCalls : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            throw new Exception("Cash expense must not call bank payment or exchange-rate APIs.");
        }
    }
}
