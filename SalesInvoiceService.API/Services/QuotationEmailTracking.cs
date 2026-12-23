using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;

namespace SalesInvoiceService.API.Services
{
    public sealed class QuotationEmailState
    {
        public DateTime EmailSentAtUtc { get; set; }
        public byte[] RowVersion { get; set; } = [];
    }

    public static class QuotationEmailTracking
    {
        public static async Task<QuotationEmailState> RecordAsync(
            SalesInvoiceDbContext context,
            int quotationId,
            DateTime sentAtUtc,
            CancellationToken cancellationToken)
        {
            var rows = await context.Database.SqlQuery<QuotationEmailState>($"""
                UPDATE estimates.SalesEstimates
                SET EmailSentAtUtc = {sentAtUtc}
                OUTPUT INSERTED.EmailSentAtUtc, INSERTED.RowVersion
                WHERE Id = {quotationId}
                """).ToListAsync(cancellationToken);
            return rows.SingleOrDefault()
                ?? throw new InvalidOperationException(
                    "The email was sent, but its quotation could not be updated. Reload before retrying.");
        }
    }
}
