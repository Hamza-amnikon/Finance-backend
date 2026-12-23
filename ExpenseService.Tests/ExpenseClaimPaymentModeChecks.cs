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
                PaymentMode = mode,
                PaymentReference = mode == "Cheque" ? "001234" : "TEST-PAY"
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

        foreach (var number in new[] { "", "12345", "1234567", "ABC123", "12 345", "١٢٣٤٥٦" })
        {
            var dto = new ExpenseClaimActionDto
            {
                Status = "Paid",
                RowVersion = Convert.ToBase64String(new byte[8]),
                PaymentMode = "Cheque",
                PaymentReference = number
            };
            Check(!Validator.TryValidateObject(dto, new ValidationContext(dto), [], true),
                "Malformed claim cheque number is rejected");
            dto.Status = "Submitted";
            Validator.ValidateObject(dto, new ValidationContext(dto), true);
        }

        ExpenseClaimWorkflow.ValidateBankDebit(125.50m, 125.50m);
        ExpenseClaimWorkflow.ValidateBankDebit(125.50m, null);
        Check(true, "Matching bank debit and legacy requests remain valid");
        foreach (var debit in new[] { 0m, -1m, 125m, 126m })
        {
            try
            {
                ExpenseClaimWorkflow.ValidateBankDebit(125.50m, debit);
            }
            catch (ValidationException)
            {
                Console.WriteLine("PASS: A different claim bank debit is rejected before posting");
                continue;
            }

            throw new InvalidOperationException("An incorrect claim bank debit was accepted.");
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
