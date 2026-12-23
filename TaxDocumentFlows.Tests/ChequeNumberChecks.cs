using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using PaymentMadeService.API.Data;
using PaymentMadeService.API.DTOs;
using PaymentMadeService.API.Models;
using PaymentMadeService.API.Repositories;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Services;

internal static class ChequeNumberChecks
{
    private const string ErrorMessage = "Cheque number must contain exactly 6 digits.";

    public static async Task RunAsync()
    {
        await using var context = new PaymentMadeDbContext(
            new DbContextOptionsBuilder<PaymentMadeDbContext>()
                .UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TABLE PaymentModes (Id INTEGER, Name TEXT, IsActive INTEGER); " +
            "INSERT INTO PaymentModes VALUES (17, 'Cheque', 1);");
        var repository = DispatchProxy.Create<IPaymentMadeRepository, RepositoryProxy>();
        var bills = new PaymentMadeService.API.Services.PaymentMadeService(context, repository);
        var invoices = new SalesInvoicePaymentService(null!, null!, null!, null!);

        foreach (var number in new[] { "", "12345", "1234567", "ABC123", "12 345", "١٢٣٤٥٦", "12345\n" })
        {
            var invoice = Invoice(number);
            Check(!Validator.TryValidateObject(invoice, new ValidationContext(invoice), [], true),
                "Invoice DTO rejects malformed cheque number");
            await RejectAsync(() => invoices.CreateAsync(1, invoice, default));
            if (number.Length > 0)
            {
                await RejectAsync(() => bills.CreateAsync(new CreatePaymentMadeDto
                {
                    RequestId = Guid.NewGuid(),
                    VendorId = Guid.NewGuid(),
                    BillId = 1,
                    BillRowVersion = new byte[8],
                    PaymentDate = new DateOnly(2026, 12, 16),
                    Amount = 10,
                    PaymentModeId = 17,
                    Reference = number
                }, default));
            }
        }

        foreach (var number in new[] { "001234", "123456", "000000", " 001234 " })
        {
            var invoice = Invoice(number);
            Validator.ValidateObject(invoice, new ValidationContext(invoice), true);
            Check(invoice.Reference == number, "Six-digit cheque numbers retain leading zeros");
        }

        foreach (var mode in new[] { "Cash", "NEFT/RTGS/IMPS" })
        {
            var invoice = Invoice("REF-ABC-123");
            invoice.PaymentMode = mode;
            Validator.ValidateObject(invoice, new ValidationContext(invoice), true);
            Check(true, "Other payment references retain their existing format");
        }
    }

    private static CreateSalesInvoicePaymentDto Invoice(string reference)
    {
        return new CreateSalesInvoicePaymentDto
        {
            RequestId = Guid.NewGuid(),
            PaymentDate = new DateOnly(2026, 12, 16),
            Amount = 10,
            PaymentMode = "Cheque",
            Reference = reference
        };
    }

    private static async Task RejectAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ArgumentException exception) when (exception.Message == ErrorMessage)
        {
            Check(true, "Payment service rejects malformed cheque before saving");
            return;
        }

        throw new InvalidOperationException("Malformed cheque number was accepted.");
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
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IPaymentMadeRepository.GetByRequestIdAsync))
            {
                return Task.FromResult<PaymentMade?>(null);
            }

            throw new InvalidOperationException("Invalid cheques must never reach a payment write.");
        }
    }
}
