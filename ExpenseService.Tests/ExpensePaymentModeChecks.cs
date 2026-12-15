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
            Status = "Recorded", Reference = "EXP-TEST", PaymentMode = mode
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
