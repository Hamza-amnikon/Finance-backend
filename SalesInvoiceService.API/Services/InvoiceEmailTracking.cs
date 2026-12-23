using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;

namespace SalesInvoiceService.API.Services
{
    public sealed class InvoiceEmailState
    {
        public DateTime EmailSentAtUtc { get; set; }
        public byte[] RowVersion { get; set; } = [];
    }

    public static class InvoiceEmailTracking
    {
        public static async Task<InvoiceEmailState> RecordAsync(
            SalesInvoiceDbContext context,
            int invoiceId,
            DateTime sentAtUtc,
            CancellationToken cancellationToken)
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var updated = await context.SalesInvoices
                .Where(invoice => invoice.Id == invoiceId)
                .ExecuteUpdateAsync(update => update.SetProperty(invoice => invoice.EmailSentAtUtc, sentAtUtc),
                    cancellationToken);
            if (updated != 1)
            {
                throw new InvalidOperationException(
                    "The email was sent, but its invoice could not be updated. Reload before retrying.");
            }

            var state = await context.SalesInvoices.AsNoTracking()
                .Where(invoice => invoice.Id == invoiceId)
                .Select(invoice => new InvoiceEmailState
                {
                    EmailSentAtUtc = invoice.EmailSentAtUtc!.Value,
                    RowVersion = invoice.RowVersion
                }).SingleAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return state;
        }
    }
}
