using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using ExpenseService.API.Repositories;
using ExpenseService.API.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SparkFinance.Http;

internal static class PettyCashChecks
{
    public static async Task RunAsync()
    {
        var database = "FinancePettyCashChecks_" + Guid.NewGuid().ToString("N");
        var connection = "Server=(localdb)\\MSSQLLocalDB;Database=" + database + ";Trusted_Connection=True;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<ExpenseDbContext>().UseSqlServer(connection).Options;
        await using var context = new ExpenseDbContext(options);
        var created = false;
        var checks = 0;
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
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA expenses");
            await context.Database.ExecuteSqlRawAsync("CREATE TABLE expenses.BankAccounts(Id int PRIMARY KEY, CompanyId int NOT NULL, UNIQUE(Id,CompanyId))");
            foreach (var batch in Regex.Split(context.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await context.Database.ExecuteSqlRawAsync(batch);
                }
            }
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA sales");
            await context.Database.ExecuteSqlRawAsync("CREATE TABLE sales.CurrencyMasters(CurrencyCode nvarchar(3),CurrencyName nvarchar(100),Symbol nvarchar(10),DecimalPlaces int,IsActive bit); INSERT sales.CurrencyMasters VALUES('INR','Rupee','Rs',2,1),('AED','Dirham','AED',2,1)");
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA accounting");
            await context.Database.ExecuteSqlRawAsync("CREATE TABLE accounting.JournalEntries(Id int PRIMARY KEY, Amount decimal(18,4)); INSERT accounting.JournalEntries VALUES(1,10000)");
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA banking");
            await context.Database.ExecuteSqlRawAsync("CREATE TABLE banking.BankTransactions(Id int PRIMARY KEY,Amount decimal(18,4)); INSERT banking.BankTransactions VALUES(1,10000)");
            context.Companies.AddRange(new Company { Name = "Petty cash office", Country = "IN", Currency = "INR" },
                new Company { Name = "Other office", Country = "IN", Currency = "INR" });
            await context.SaveChangesAsync();
            var company = await context.Companies.OrderBy(row => row.Id).Select(row => row.Id).FirstAsync();
            var other = await context.Companies.OrderByDescending(row => row.Id).Select(row => row.Id).FirstAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"INSERT expenses.BankAccounts VALUES(1,{company}),(2,{other})");
            var firstMonth = new DateOnly(DateTime.Today.Year - 1, 10, 1);
            var nextMonth = firstMonth.AddMonths(1);
            async Task<int> Funding(decimal amount, DateOnly date, bool funding = true, string status = "Recorded")
            {
                await using var db = new ExpenseDbContext(options);
                var expense = new Expense
                {
                    RequestId = Guid.NewGuid(), CompanyId = company, BankAccountId = 1, Date = date,
                    Supplier = "Cash custodian", Category = "Petty cash", IsPettyCashFunding = funding,
                    Amount = amount, Currency = "INR", CurrencyDecimalPlaces = 2, Rate = 1,
                    RateBaseCurrency = "INR", RateQuoteCurrency = "INR", RateDate = date,
                    Status = status, PaymentMode = "Cash", Reference = Guid.NewGuid().ToString("N")
                };
                await new ExpenseRepository(db).SaveAsync(expense, null, default);
                return expense.Id;
            }
            PettyCashSpendingDto Spending(decimal amount, DateOnly? date = null) => new()
            {
                RequestId = Guid.NewGuid(), CompanyId = company, Currency = "INR", Amount = amount,
                Date = date ?? firstMonth.AddDays(1), PaidTo = "Shop", Category = "Stationery", Purpose = "Office supplies"
            };
            async Task<PettyCashSpending> Record(PettyCashSpendingDto dto)
            {
                await using var db = new ExpenseDbContext(options);
                return await new PettyCashService(db).RecordAsync(dto, "Tester", default);
            }
            async Task<JsonElement> Report(DateOnly month)
            {
                await using var db = new ExpenseDbContext(options);
                return JsonSerializer.SerializeToElement(await new PettyCashService(db).GetAsync(company, "INR", month, default));
            }
            async Task Reject(Func<Task> action, string description)
            {
                try
                {
                    await action();
                }
                catch (ValidationException)
                {
                    Check(true, description);
                    return;
                }
                throw new Exception("Expected rejection: " + description);
            }
            void Check(bool success, string description)
            {
                if (!success)
                {
                    throw new Exception(description);
                }
                checks++;
                Console.WriteLine("PASS " + description);
            }
            var fundingId = await Funding(10000, firstMonth);
            await Funding(20000, firstMonth, funding: false);
            await Funding(50000, firstMonth, status: "Draft");
            var request = Spending(2000);
            var spending = await Record(request);
            var retry = await Record(request);
            Check(retry.Id == spending.Id && await context.PettyCashSpendings.CountAsync() == 1, "Retries return the same spending record");
            var october = await Report(firstMonth);
            Check(october.GetProperty("Added").GetDecimal() == 10000 && october.GetProperty("Spent").GetDecimal() == 2000 &&
                october.GetProperty("Remaining").GetDecimal() == 8000, "Only recorded funding counts; ordinary expenses and drafts are excluded");
            await Funding(5000, nextMonth);
            var november = await Report(nextMonth);
            Check(november.GetProperty("Opening").GetDecimal() == 8000 && november.GetProperty("Added").GetDecimal() == 5000 &&
                november.GetProperty("Remaining").GetDecimal() == 13000, "Unused funds carry forward and next month funding is added");
            request.Amount = 2100;
            await Reject(() => Record(request), "Reusing a request ID with changed details is rejected");
            await Reject(() => Record(Spending(8000.01m)), "A backdated expense cannot use next month funding");
            await Reject(() => Record(Spending(14000, nextMonth.AddDays(1))), "Spending cannot exceed available funds");
            await Reject(() => Record(Spending(1.001m)), "Currency decimal precision is enforced");
            await Reject(() => Record(Spending(1, DateOnly.FromDateTime(DateTime.Today).AddDays(1))), "Future spending is rejected");
            var foreignCompany = Spending(1);
            foreignCompany.CompanyId = other;
            await Reject(() => Record(foreignCompany), "Another company cannot spend these funds");
            var foreignCurrency = Spending(1);
            foreignCurrency.Currency = "AED";
            await Reject(() => Record(foreignCurrency), "Another currency cannot spend these funds");
            Check(await context.PettyCashSpendings.CountAsync() == 1, "Rejected requests leave no spending rows");
            await Reject(async () =>
            {
                await using var db = new ExpenseDbContext(options);
                var row = await db.Expenses.SingleAsync(row => row.Id == fundingId);
                row.Status = "Voided";
                await new ExpenseRepository(db).SaveAsync(row, row.RowVersion, default);
            }, "Funding cannot be voided while needed by spending");
            Check((await Report(firstMonth)).GetProperty("Added").GetDecimal() == 10000, "Rejected funding void leaves balances unchanged");
            await using (var db = new ExpenseDbContext(options))
            {
                var service = new PettyCashService(db);
                var dto = new PettyCashVoidDto { RowVersion = spending.RowVersion, Reason = "Entered in error" };
                await service.VoidAsync(spending.Id, dto, default);
                await service.VoidAsync(spending.Id, dto, default);
            }
            Check((await Report(firstMonth)).GetProperty("Remaining").GetDecimal() == 10000 && await context.PettyCashSpendings.CountAsync() == 1,
                "Voiding restores the balance once and preserves the record");
            var concurrent = await Task.WhenAll(TryRecord(Spending(9000)), TryRecord(Spending(9000)));
            Check(concurrent.Count(row => row) == 1 && (await Report(firstMonth)).GetProperty("Remaining").GetDecimal() == 1000,
                "Concurrent spending cannot overdraw petty cash");
            Check(await context.Expenses.CountAsync() == 4 &&
                await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM accounting.JournalEntries").SingleAsync() == 1 &&
                await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync() == 1,
                "Recording, retrying and voiding tracker spending creates no expense, journal or bank movement");
            async Task<IActionResult?> Authorize(int selected, string method, string action, bool allowCreate)
            {
                using var client = new HttpClient(new AccessResponse(company, allowCreate));
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Services:AuthService:CompanyAccessUrl"] = "http://localhost/api/auth/company-access"
                }).Build();
                var access = new FinanceCompanyAccess(client, configuration, NullLogger<FinanceCompanyAccess>.Instance);
                var http = new DefaultHttpContext();
                http.Request.Method = method;
                var descriptor = new ActionDescriptor { RouteValues = new Dictionary<string, string?> { ["action"] = action } };
                var actionContext = new ActionContext(http, new RouteData(), descriptor, new ModelStateDictionary());
                var arguments = new Dictionary<string, object?> { ["companyId"] = selected };
                var executing = new ActionExecutingContext(actionContext, [], arguments, new object());
                await new PettyCashAccessFilter(access, context).OnActionExecutionAsync(executing,
                    () => Task.FromResult(new ActionExecutedContext(actionContext, [], new object())));
                return executing.Result;
            }
            Check(await Authorize(other, "GET", "Get", true) is NotFoundResult, "API scope prevents reading another company's tracker");
            Check(await Authorize(company, "POST", "Record", false) is StatusCodeResult { StatusCode: 403 },
                "Read-only company access cannot record spending");
            Check(await Authorize(company, "POST", "Record", true) == null, "Authorized creators can record spending for their company");

            // Reproduce the user's carry-forward and new-month top-up using the real expense save path.
            await context.Database.ExecuteSqlRawAsync("""
                ALTER TABLE expenses.BankAccounts ADD
                    Name nvarchar(160) NOT NULL DEFAULT 'Test funding account',
                    Currency nvarchar(3) NOT NULL DEFAULT 'INR',
                    CurrencyDecimalPlaces int NOT NULL DEFAULT 2,
                    LastFour nvarchar(4) NOT NULL DEFAULT '0001';
                """);
            async Task<ExpenseResponseDto> SaveFunding(ExpenseDto dto)
            {
                await using var db = new ExpenseDbContext(options);
                var service = new ExpenseService.API.Services.ExpenseService(
                    new ExpenseRepository(db),
                    new ExpenseLookupService(new ExpenseLookupRepository(db)),
                    new SameCurrencyRates());
                return await service.SaveAsync(null, dto, default);
            }
            ExpenseDto TopUp(decimal amount, DateOnly date) => new()
            {
                RequestId = Guid.NewGuid(),
                CompanyId = other,
                BankAccountId = 2,
                Date = date,
                Supplier = "Cash custodian",
                Category = "Cash On Hand",
                IsPettyCashFunding = true,
                Amount = amount,
                Currency = "INR",
                Rate = 1,
                RateBaseCurrency = "INR",
                RateQuoteCurrency = "INR",
                RateDate = date,
                Status = "Recorded",
                PaymentMode = "Cash",
                Reference = "FUND-" + date
            };
            await SaveFunding(TopUp(20000, firstMonth));
            var sixHundred = Spending(600);
            sixHundred.CompanyId = other;
            var sixHundredRecord = await Record(sixHundred);
            var opening = JsonSerializer.SerializeToElement(await new PettyCashService(context).GetAsync(other, "INR", nextMonth, default));
            Check(opening.GetProperty("Opening").GetDecimal() == 19400 && opening.GetProperty("Remaining").GetDecimal() == 19400,
                "INR 20,000 funding minus INR 600 spending carries INR 19,400 into the next month");
            var financialBeforeOverspending = await FinancialSnapshot();
            foreach (var excessiveAmount in new[] { 19400.01m, 20000m, 25000m })
            {
                var excessiveSpending = Spending(excessiveAmount, firstMonth.AddDays(2));
                excessiveSpending.CompanyId = other;
                await Reject(() => Record(excessiveSpending),
                    $"Spending INR {excessiveAmount:N2} is blocked against the remaining INR 19,400");
            }
            var afterOverspending = JsonSerializer.SerializeToElement(await new PettyCashService(context).GetAsync(other, "INR", firstMonth, default));
            Check(afterOverspending.GetProperty("Remaining").GetDecimal() == 19400 &&
                afterOverspending.GetProperty("Spent").GetDecimal() == 600 &&
                await context.PettyCashSpendings.CountAsync(row => row.CompanyId == other) == 1,
                "Rejected overspending leaves INR 19,400 available and only the original INR 600 spending record");
            Check(financialBeforeOverspending == await FinancialSnapshot(),
                "Rejected overspending changes no expense, journal or bank data used by ledger and financial reports");
            var topUp = TopUp(10000, nextMonth);
            var savedFunding = await SaveFunding(topUp);
            var fundingRetry = await SaveFunding(topUp);
            var toppedUp = JsonSerializer.SerializeToElement(await new PettyCashService(context).GetAsync(other, "INR", nextMonth, default));
            Check(savedFunding.Id == fundingRetry.Id && await context.Expenses.CountAsync(row => row.CompanyId == other) == 2 &&
                toppedUp.GetProperty("Opening").GetDecimal() == 19400 && toppedUp.GetProperty("Added").GetDecimal() == 10000 &&
                toppedUp.GetProperty("Remaining").GetDecimal() == 29400,
                "Saving and retrying next month INR 10,000 funding produces INR 29,400, with no duplicate expense or funding");
            Check(await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM accounting.JournalEntries").SingleAsync() == 1 &&
                await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync() == 1,
                "Carry-forward and tracker calculations create no extra journals or bank movements");

            async Task<string> FinancialSnapshot()
            {
                await using var db = new ExpenseDbContext(options);
                return JsonSerializer.Serialize(new
                {
                    Expenses = await db.Expenses.AsNoTracking().OrderBy(row => row.Id)
                        .Select(row => new
                        {
                            row.Id, row.RequestId, row.CompanyId, row.BankAccountId, row.Date,
                            row.Supplier, row.Category, row.IsPettyCashFunding, row.Amount, row.Currency,
                            row.Rate, row.RateBaseCurrency, row.RateQuoteCurrency, row.Status, row.Reference,
                            row.PaymentMode, row.RowVersion
                        }).ToListAsync(),
                    Journals = await db.Database.SqlQuery<decimal>($"SELECT Amount AS Value FROM accounting.JournalEntries").ToListAsync(),
                    BankMovements = await db.Database.SqlQuery<decimal>($"SELECT Amount AS Value FROM banking.BankTransactions").ToListAsync()
                });
            }
            var financialBeforeVoid = await FinancialSnapshot();
            var voidSixHundred = new PettyCashVoidDto
            {
                RowVersion = sixHundredRecord.RowVersion,
                Reason = "Isolated test: restore the INR 600 spending"
            };
            await using (var db = new ExpenseDbContext(options))
            {
                await new PettyCashService(db).VoidAsync(sixHundredRecord.Id, voidSixHundred, default);
            }
            var restored = JsonSerializer.SerializeToElement(await new PettyCashService(context).GetAsync(other, "INR", firstMonth, default));
            Check(restored.GetProperty("Added").GetDecimal() == 20000 && restored.GetProperty("Spent").GetDecimal() == 0 &&
                restored.GetProperty("Remaining").GetDecimal() == 20000,
                "Voiding the INR 600 spending restores the original month from INR 19,400 to INR 20,000");
            await using (var db = new ExpenseDbContext(options))
            {
                await new PettyCashService(db).VoidAsync(sixHundredRecord.Id, voidSixHundred, default);
            }
            var retained = await context.PettyCashSpendings.AsNoTracking().SingleAsync(row => row.Id == sixHundredRecord.Id);
            Check(retained.Status == "Voided" && retained.Amount == 600 && retained.VoidReason == voidSixHundred.Reason &&
                retained.VoidedAtUtc.HasValue && await context.PettyCashSpendings.CountAsync(row => row.CompanyId == other) == 1,
                "Retrying the INR 600 void preserves one history record and does not restore the amount twice");
            var followingMonth = JsonSerializer.SerializeToElement(await new PettyCashService(context).GetAsync(other, "INR", nextMonth, default));
            Check(followingMonth.GetProperty("Opening").GetDecimal() == 20000 && followingMonth.GetProperty("Remaining").GetDecimal() == 30000,
                "Restored cash carries forward correctly, including the separate test month funding");
            Check(financialBeforeVoid == await FinancialSnapshot(),
                "Voiding and retrying changes no expense, journal or bank data used by ledger and financial reports");
            Check(await context.Expenses.AnyAsync(row => row.Id == savedFunding.Id && row.PaymentMode == "Cash" && row.BankAccountId == null),
                "Recorded cash funding persists without a bank account in SQL Server");
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE expenses.Expenses SET PaymentMode='NEFT/RTGS/IMPS' WHERE Id={savedFunding.Id}");
                throw new InvalidOperationException("Database allowed a recorded bank payment without a bank account.");
            }
            catch (SqlException exception) when (exception.Number == 547)
            {
                Check(true, "Database still blocks recorded bank payments with no paying account");
            }
            Console.WriteLine($"{checks} petty cash checks passed.");

            async Task<bool> TryRecord(PettyCashSpendingDto dto)
            {
                try
                {
                    await Record(dto);
                    return true;
                }
                catch (ValidationException)
                {
                    return false;
                }
            }
        }
        finally
        {
            if (created)
            {
                await context.Database.EnsureDeletedAsync();
            }
        }
    }

    private sealed class SameCurrencyRates : IExpenseExchangeRateService
    {
        public Task<ExpenseExchangeRateDto> GetRateAsync(string baseCurrency, string quoteCurrency, DateOnly date, CancellationToken cancellationToken)
        {
            if (baseCurrency != quoteCurrency)
            {
                throw new InvalidOperationException("This test only supports same-currency funding.");
            }
            return Task.FromResult(new ExpenseExchangeRateDto
            {
                Rate = 1,
                RateBaseCurrency = baseCurrency,
                RateQuoteCurrency = quoteCurrency,
                RateDate = date
            });
        }
    }

    private sealed class AccessResponse(int company, bool allowCreate) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    IsAdmin = false, Branches = Array.Empty<object>(), CompanyIds = new[] { company }, ActorId = "Tester",
                    CreatableCompanyIds = allowCreate ? new[] { company } : Array.Empty<int>(),
                    EditableCompanyIds = Array.Empty<int>(), VoidableCompanyIds = Array.Empty<int>()
                })
            });
        }
    }
}
