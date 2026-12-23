using System.ComponentModel.DataAnnotations;
using System.Reflection;
using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using ExpenseService.API.Repositories;
using ExpenseService.API.Services;
using Microsoft.EntityFrameworkCore;
using ApplicationService = ExpenseService.API.Services.ExpenseService;

internal static class ExpensePaymentModeChecks
{
    public static async Task RunAsync()
    {
        var repository = DispatchProxy.Create<IExpenseRepository, RepositoryProxy>();
        var proxy = (RepositoryProxy)(object)repository;
        var lookups = DispatchProxy.Create<IExpenseLookupService, LookupProxy>();
        var rates = DispatchProxy.Create<IExpenseExchangeRateService, RateProxy>();
        var service = new ApplicationService(repository, lookups, rates);
        foreach (var mode in new[] { "Cash", "Cheque", "NEFT/RTGS/IMPS" })
        {
            var dto = Request(mode);
            var saved = await service.SaveAsync(null, dto, default);
            Check(saved.PaymentMode == mode && proxy.Rows[saved.Id].PaymentMode == mode,
                mode + " is saved and returned with the expense");
            Check((await service.GetByIdAsync(saved.Id, "INR", default)).PaymentMode == mode,
                mode + " remains available when reopening the expense");
            Check((await service.SaveAsync(null, dto, default)).Id == saved.Id,
                "Retrying the same expense does not create another record");
            dto.PaymentMode = mode == "Cash" ? "Cheque" : "Cash";
            await Reject(() => service.SaveAsync(null, dto, default),
                "A retry cannot silently change the saved payment mode");
        }

        foreach (var invalid in new[] { "Card", "NEFT", "RTGS", "IMPS" })
        {
            await Reject(() => service.SaveAsync(null, Request(invalid), default),
                "Unsupported expense mode is rejected: " + invalid);
        }

        foreach (var number in new[] { "", "12345", "1234567", "ABC123", "12 345", "١٢٣٤٥٦" })
        {
            var dto = Request("Cheque");
            dto.Reference = number;
            await Reject(() => service.SaveAsync(null, dto, default),
                "Malformed expense cheque number is rejected");
        }

        var bankDebit = Request("NEFT/RTGS/IMPS");
        bankDebit.BankAmount = bankDebit.Amount;
        var bankDebitSaved = await service.SaveAsync(null, bankDebit, default);
        Check(bankDebitSaved.Amount == bankDebit.BankAmount,
            "Actual bank debit matches the recorded expense amount");
        bankDebit.RequestId = Guid.NewGuid();
        bankDebit.BankAmount = bankDebit.Amount - 1;
        await Reject(() => service.SaveAsync(null, bankDebit, default),
            "An unexplained bank debit difference cannot be silently ignored");

        var cash = Request("Cash");
        cash.BankAccountId = null;
        var cashSaved = await service.SaveAsync(null, cash, default);
        Check(cashSaved.Amount == 100 && cashSaved.BankAccountId == null && proxy.Rows[cashSaved.Id].BankAccountId == null,
            "Cash expense records using only the expense amount and no bank account");
        Check((await service.SaveAsync(null, cash, default)).Id == cashSaved.Id,
            "Retrying a cash expense without bank fields returns the same record");
        var staleCash = Request("Cash");
        staleCash.BankAccountId = 999;
        staleCash.BankAmount = 2000;
        var staleCashSaved = await service.SaveAsync(null, staleCash, default);
        Check(staleCashSaved.BankAccountId == null && staleCash.BankAmount == null && staleCashSaved.Amount == 100,
            "Stale bank account and debit values are discarded for Cash without changing the expense amount");
        foreach (var bankMode in new[] { "Cheque", "NEFT/RTGS/IMPS" })
        {
            var missingBank = Request(bankMode);
            missingBank.BankAccountId = null;
            await Reject(() => service.SaveAsync(null, missingBank, default),
                bankMode + " still requires a paying bank account");
        }
        proxy.Rows[cashSaved.Id].BankAccountId = 7;
        Check((await service.SaveAsync(null, cash, default)).Id == cashSaved.Id && proxy.Rows[cashSaved.Id].BankAccountId == 7,
            "Legacy cash retries ignore saved bank metadata and preserve the original recorded expense");

        var draft = Request("NEFT/RTGS/IMPS");
        draft.Status = "Draft";
        var draftSaved = await service.SaveAsync(null, draft, default);
        draft.PaymentMode = "Cash";
        draft.Status = "Recorded";
        draft.RowVersion = draftSaved.RowVersion;
        var recordedCash = await service.SaveAsync(draftSaved.Id, draft, default);
        Check(recordedCash.Status == "Recorded" && recordedCash.BankAccountId == null && proxy.Rows[recordedCash.Id].BankAccount == null,
            "Switching a draft from bank payment to Cash clears the selected bank before recording");

        var legacy = await service.SaveAsync(null, Request(""), default);
        Check(legacy.PaymentMode == "", "Legacy expenses do not acquire an invented payment mode");
        await using var context = new ExpenseDbContext(
            new DbContextOptionsBuilder<ExpenseDbContext>()
                .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=UnusedModelCheck;Trusted_Connection=True").Options);
        Check(!context.Database.HasPendingModelChanges(), "The expense migration snapshot matches the updated model");
    }

    private static ExpenseDto Request(string mode)
    {
        var date = DateOnly.FromDateTime(DateTime.Today);
        return new ExpenseDto
        {
            RequestId = Guid.NewGuid(), CompanyId = 1, BankAccountId = 7,
            Date = date, Supplier = "Test supplier", Category = "Office",
            Amount = 100, Currency = "INR", Rate = 1,
            RateBaseCurrency = "INR", RateQuoteCurrency = "INR", RateDate = date,
            Status = "Recorded", Reference = mode == "Cheque" ? "001234" : "EXP-TEST", PaymentMode = mode
        };
    }

    private static async Task Reject(Func<Task<ExpenseResponseDto>> action, string message)
    {
        try
        {
            await action();
        }
        catch (ValidationException)
        {
            Console.WriteLine("PASS: " + message);
            return;
        }
        throw new InvalidOperationException(message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
        Console.WriteLine("PASS: " + message);
    }

    public class RepositoryProxy : DispatchProxy
    {
        public Dictionary<int, Expense> Rows { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IExpenseRepository.GetByRequestIdAsync):
                    return Task.FromResult(Rows.Values.SingleOrDefault(row => row.RequestId == (Guid)args![0]!));
                case nameof(IExpenseRepository.GetByIdAsync):
                    return Task.FromResult(Rows.GetValueOrDefault((int)args![0]!));
                case nameof(IExpenseRepository.GetCompanyAsync):
                    return Task.FromResult<Company?>(new Company { Id = 1, Name = "Test company", Currency = "INR" });
                case nameof(IExpenseRepository.GetAccountAsync):
                    return Task.FromResult<BankAccount?>(new BankAccount { Id = 7, CompanyId = 1, Name = "Test bank", Currency = "INR" });
                case nameof(IExpenseRepository.SaveAsync):
                    var expense = (Expense)args![0]!;
                    expense.Id = expense.Id == 0 ? Rows.Count + 1 : expense.Id;
                    expense.RowVersion = new byte[8];
                    Rows[expense.Id] = expense;
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(method?.Name);
            }
        }
    }

    public class LookupProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IExpenseLookupService.ResolveCurrencyAsync))
            {
                return Task.FromResult(new ExpenseCurrencyLookup { CurrencyCode = "INR", DecimalPlaces = 2, IsActive = true });
            }
            throw new NotSupportedException(method?.Name);
        }
    }

    public class RateProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            return Task.FromResult(new ExpenseExchangeRateDto
            {
                Rate = 1, RateBaseCurrency = "INR", RateQuoteCurrency = "INR", RateDate = (DateOnly)args![2]!
            });
        }
    }
}
