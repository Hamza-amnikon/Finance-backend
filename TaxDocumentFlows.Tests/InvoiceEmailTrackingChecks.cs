using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Services;

internal static class InvoiceEmailTrackingChecks
{
    public static async Task RunAsync()
    {
        await using var context = new SalesInvoiceDbContext(
            new DbContextOptionsBuilder<SalesInvoiceDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE SalesInvoices (Id INTEGER PRIMARY KEY, EmailSentAtUtc TEXT NULL, RowVersion BLOB, GrandTotal NUMERIC);
            INSERT INTO SalesInvoices VALUES (1, NULL, X'0102030405060708', 1000);
            """);
        var sentAt = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
        var state = await InvoiceEmailTracking.RecordAsync(context, 1, sentAt, default);
        Check(state.EmailSentAtUtc == sentAt && state.RowVersion.SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }),
            "Successful invoice email returns the saved timestamp and current row version");
        var reopened = await context.SalesInvoices.AsNoTracking().Where(invoice => invoice.Id == 1)
            .Select(invoice => invoice.EmailSentAtUtc).SingleAsync();
        Check(reopened == sentAt, "Reopened invoices retain confirmed email status");
        var resentAt = sentAt.AddHours(1);
        Check((await InvoiceEmailTracking.RecordAsync(context, 1, resentAt, default)).EmailSentAtUtc == resentAt,
            "Resending remains supported and updates the email timestamp");
        Check(await context.Database.SqlQuery<decimal>($"SELECT GrandTotal AS Value FROM SalesInvoices WHERE Id=1").SingleAsync() == 1000m,
            "Email tracking does not change invoice totals");
        try
        {
            await InvoiceEmailTracking.RecordAsync(context, 999, sentAt, default);
        }
        catch (InvalidOperationException)
        {
            Check(true, "A missing invoice cannot be marked as emailed");
            return;
        }

        throw new InvalidOperationException("A missing invoice was accepted.");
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
