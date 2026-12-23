using System.Reflection;
using System.Text.RegularExpressions;
using AccountingService.API.Data;
using AccountingService.API.Models;
using ExpenseService.API.Controllers;
using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using ExpenseService.API.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

internal static class CashClaimPaymentChecks
{
    public static async Task RunAsync()
    {
        var database = "FinanceCashClaimChecks_" + Guid.NewGuid().ToString("N");
        var connection = "Server=(localdb)\\MSSQLLocalDB;Database=" + database + ";Trusted_Connection=True;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<ExpenseDbContext>().UseSqlServer(connection).Options;
        await using var expenses = new ExpenseDbContext(options);
        await using var accounting = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection).Options);
        var created = false;
        try
        {
            await using (var master = new SqlConnection("Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True"))
            {
                await master.OpenAsync();
                await using var command = master.CreateCommand();
                command.CommandText = "CREATE DATABASE [" + database + "]";
                await command.ExecuteNonQueryAsync();
                created = true;
            }
            await expenses.Database.ExecuteSqlRawAsync("CREATE SCHEMA expenses");
            await expenses.Database.ExecuteSqlRawAsync("CREATE TABLE expenses.BankAccounts (Id int PRIMARY KEY,CompanyId int NOT NULL,UNIQUE(Id,CompanyId))");
            foreach (var batch in Regex.Split(expenses.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await expenses.Database.ExecuteSqlRawAsync(batch);
                }
            }
            foreach (var batch in Regex.Split(accounting.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await accounting.Database.ExecuteSqlRawAsync(batch);
                }
            }
            await expenses.Database.ExecuteSqlRawAsync("CREATE SCHEMA banking");
            await expenses.Database.ExecuteSqlRawAsync("CREATE TABLE banking.BankTransactions (Id int IDENTITY PRIMARY KEY,Amount decimal(18,4))");
            var company = new Company { Name = "Claim office", Country = "IN", Currency = "INR" };
            var otherCompany = new Company { Name = "Other office", Country = "IN", Currency = "INR" };
            expenses.Companies.AddRange(company, otherCompany);
            await expenses.SaveChangesAsync();
            var cash = new Account { CompanyId = company.Id, Code = "1110", Name = "Cash on Hand", SystemKey = "CASH_ON_HAND", Type = AccountType.Asset, NormalBalance = AccountNormalBalance.Debit };
            var foreignCash = new Account { CompanyId = otherCompany.Id, Code = "1110", Name = "Other cash", SystemKey = "CASH_ON_HAND", Type = AccountType.Asset, NormalBalance = AccountNormalBalance.Debit };
            var bank = new Account { CompanyId = company.Id, Code = "1121", Name = "Bank", Type = AccountType.Asset, NormalBalance = AccountNormalBalance.Debit };
            var cost = new Account { CompanyId = company.Id, Code = "5230", Name = "Travel", Type = AccountType.Expense, NormalBalance = AccountNormalBalance.Debit };
            var payable = new Account { CompanyId = company.Id, Code = "2111", Name = "Employee payable", Type = AccountType.Liability, NormalBalance = AccountNormalBalance.Credit };
            accounting.Accounts.AddRange(cash, foreignCash, bank, cost, payable);
            await accounting.SaveChangesAsync();
            var environment = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" }).Environment;
            var today = DateOnly.FromDateTime(DateTime.Today);
            async Task<ExpenseClaim> Seed(string reference)
            {
                var claim = new ExpenseClaim
                {
                    RequestId = Guid.NewGuid(), CompanyId = company.Id, Branch = "Claim office", Currency = "INR",
                    ReportingCurrency = "INR", Date = today.AddDays(-2), Reference = reference, Employee = "Employee",
                    Category = "Travel", Purpose = "Client visit", Amount = 125, ExchangeRate = 1, Status = "Approved",
                    CreatedBy = "Employee", ApprovedBy = "Approver", ApprovedDate = today.AddDays(-1),
                    ExpenseAccountId = cost.Id, PayableAccountId = payable.Id
                };
                expenses.ExpenseClaims.Add(claim);
                await expenses.SaveChangesAsync();
                accounting.JournalEntries.Add(new JournalEntry
                {
                    CompanyId = company.Id, EntryNumber = "CLM-" + claim.Id + "-approval", EntryDate = today.AddDays(-1),
                    Branch = claim.Branch, Currency = "INR", ExchangeRate = 1, Narration = "Claim approval", Reference = reference,
                    Source = JournalEntrySource.Expense, SourceDocumentId = "Claim:" + claim.Id + ":approval", SourceDocumentNumber = reference,
                    Status = JournalEntryStatus.Posted, TotalDebit = 125, TotalCredit = 125, PostedDate = DateTime.UtcNow,
                    Lines = [
                        new JournalEntryLine { CompanyId = company.Id, LineNumber = 1, AccountId = cost.Id, Description = "Claim cost", DebitAmount = 125, BaseDebitAmount = 125 },
                        new JournalEntryLine { CompanyId = company.Id, LineNumber = 2, AccountId = payable.Id, Description = "Employee payable", CreditAmount = 125, BaseCreditAmount = 125 }
                    ]
                });
                await accounting.SaveChangesAsync();
                return claim;
            }
            ExpenseClaimActionDto Request(ExpenseClaim claim, string mode = "Cash", int? account = null)
            {
                return new ExpenseClaimActionDto { Status = "Paid", PaymentMode = mode, PaymentReference = "PAY-" + claim.Id,
                    PaidDate = today, PaymentAccountId = account, RowVersion = Convert.ToBase64String(claim.RowVersion), BankAmount = null };
            }
            async Task<IActionResult> Pay(ExpenseClaim claim, ExpenseClaimActionDto dto, bool allowed = true)
            {
                await using var requestContext = new ExpenseDbContext(options);
                var controller = new ExpenseClaimsController(requestContext,
                    DispatchProxy.Create<IExpenseLookupService, RejectCalls>(),
                    DispatchProxy.Create<IExpenseExchangeRateService, RejectCalls>(), environment);
                var scopeType = typeof(ExpenseClaimsController).Assembly.GetType("SparkFinance.Http.FinanceCompanyScope")!;
                var scope = Activator.CreateInstance(scopeType, [200, null])!;
                scopeType.GetProperty("ActorId")!.SetValue(scope, "Payer");
                scopeType.GetProperty("CompanyIds")!.SetValue(scope, new[] { company.Id });
                scopeType.GetProperty("PostableCompanyIds")!.SetValue(scope, allowed ? new[] { company.Id } : Array.Empty<int>());
                var http = new DefaultHttpContext();
                http.Items[typeof(ExpenseClaimAccessFilter)] = scope;
                controller.ControllerContext = new ControllerContext { HttpContext = http };
                return await controller.ChangeStatus(claim.Id, dto, default);
            }
            async Task<List<JournalEntry>> Journals(ExpenseClaim claim)
            {
                return await accounting.JournalEntries.AsNoTracking().Include(row => row.Lines)
                    .Where(row => row.SourceDocumentId == "Claim:" + claim.Id + ":approval" || row.SourceDocumentId == "Claim:" + claim.Id + ":payment")
                    .ToListAsync();
            }
            var first = await Seed("CASH-1");
            var request = Request(first, account: bank.Id);
            Check(await Pay(first, request) is OkObjectResult, "Cash reimbursement succeeds even if a client supplies a bank ledger");
            var journals = await Journals(first);
            var payment = journals.Single(row => row.SourceDocumentId!.EndsWith(":payment"));
            Check(journals.Count == 2 && payment.Lines.Single(row => row.AccountId == cash.Id).CreditAmount == 125 &&
                payment.Lines.Single(row => row.AccountId == payable.Id).DebitAmount == 125,
                "Payment debits employee payable and credits Cash on Hand, with no second expense");
            Check(!payment.Lines.Any(row => row.AccountId == bank.Id) &&
                await expenses.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync() == 0,
                "Cash reimbursement creates neither a bank ledger credit nor a bank withdrawal");
            var reopened = await expenses.ExpenseClaims.AsNoTracking().SingleAsync(row => row.Id == first.Id);
            Check(reopened.PaymentAccountId == cash.Id && reopened.PaymentMode == "Cash" && reopened.Status == "Paid", "Cash payment source persists when the claim is reopened");
            Check(await Pay(first, request) is ConflictObjectResult && (await Journals(first)).Count == 2,
                "Retrying the payment cannot duplicate the reimbursement journal");

            var concurrent = await Seed("CASH-CONCURRENT");
            var outcomes = await Task.WhenAll(Pay(concurrent, Request(concurrent)), Pay(concurrent, Request(concurrent)));
            Check(outcomes.Count(row => row is OkObjectResult) == 1 && outcomes.Count(row => row is ConflictObjectResult) == 1 &&
                (await Journals(concurrent)).Count == 2, "Concurrent payments post the claim exactly once");
            var foreign = await Seed("CASH-FOREIGN");
            Check(await Pay(foreign, Request(foreign, account: foreignCash.Id)) is OkObjectResult &&
                (await Journals(foreign)).Single(row => row.SourceDocumentId!.EndsWith(":payment")).Lines.Any(row => row.AccountId == cash.Id && row.CreditAmount == 125),
                "Cash selection is scoped to the claim company and ignores a supplied foreign account");

            await accounting.Accounts.Where(row => row.Id == cash.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsActive, false));
            var invalid = await Seed("CASH-MISSING");
            Check(await Pay(invalid, Request(invalid)) is BadRequestObjectResult && (await Journals(invalid)).Count == 1 &&
                (await expenses.ExpenseClaims.AsNoTracking().SingleAsync(row => row.Id == invalid.Id)).Status == "Approved",
                "Missing or inactive cash setup leaves the claim approved and creates no payment journal");
            await accounting.Accounts.Where(row => row.Id == cash.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsActive, true));
            var denied = await Seed("CASH-DENIED");
            Check(await Pay(denied, Request(denied), false) is ConflictObjectResult && (await Journals(denied)).Count == 1,
                "Automatic cash routing preserves payment permissions");
            var electronic = await Seed("ELECTRONIC");
            Check(await Pay(electronic, Request(electronic, "NEFT/RTGS/IMPS", bank.Id)) is OkObjectResult &&
                (await Journals(electronic)).Single(row => row.SourceDocumentId!.EndsWith(":payment")).Lines.Any(row => row.AccountId == bank.Id && row.CreditAmount == 125),
                "Electronic reimbursement retains its selected bank ledger");
        }
        finally
        {
            if (created)
            {
                await expenses.Database.EnsureDeletedAsync();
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
            throw new Exception("Cash claim payment must use its saved approval and not call external services.");
        }
    }
}
