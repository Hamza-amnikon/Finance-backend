using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using ExpenseService.API.Services;
using Microsoft.EntityFrameworkCore;

internal static class ExpenseClaimPaymentModeChecks
{
    public static void Run()
    {
        foreach (var mode in new[] { "Cash", "Cheque", "NEFT/RTGS/IMPS" })
        {
            Check(ExpenseClaimWorkflow.ValidatePaymentMode(" " + mode + " ") == mode,
                "Claim payment mode is accepted and trimmed: " + mode);
            var dto = new ExpenseClaimActionDto
            {
                Status = "Paid",
                RowVersion = Convert.ToBase64String(new byte[8]),
                PaymentMode = mode
            };
            Validator.ValidateObject(dto, new ValidationContext(dto), true);
            var claim = new ExpenseClaim { PaymentMode = mode };
            var reopened = JsonSerializer.Deserialize<ExpenseClaim>(JsonSerializer.Serialize(claim));
            Check(reopened?.PaymentMode == mode, "Claim details retain the payment mode: " + mode);
        }

        foreach (var invalid in new string?[] { null, "", " ", "NEFT", "RTGS", "IMPS", "Card" })
        {
            try
            {
                ExpenseClaimWorkflow.ValidatePaymentMode(invalid);
            }
            catch (ValidationException)
            {
                Console.WriteLine("PASS: Missing or unsupported claim payment mode is rejected");
                continue;
            }
            throw new InvalidOperationException("Unsupported claim payment mode was accepted.");
        }

        Check(new ExpenseClaim().PaymentMode == "", "Historical claims are not assigned an invented payment mode");
        using var context = new ExpenseDbContext(new DbContextOptionsBuilder<ExpenseDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=UnusedModelCheck;Trusted_Connection=True").Options);
        Check(!context.Database.HasPendingModelChanges(), "The claim migration snapshot matches the updated model");
        var property = context.Model.FindEntityType(typeof(ExpenseClaim))?.FindProperty(nameof(ExpenseClaim.PaymentMode));
        Check(property?.GetMaxLength() == 50 && !property.IsNullable,
            "Claim payment mode is mapped as a persisted required string");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
        Console.WriteLine("PASS: " + message);
    }
}
