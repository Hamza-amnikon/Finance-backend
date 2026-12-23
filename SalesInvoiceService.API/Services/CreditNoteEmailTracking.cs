using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;

namespace SalesInvoiceService.API.Services
{
    public sealed class CreditNoteEmailState
    {
        public DateTime EmailSentAtUtc { get; set; }
        public byte[] RowVersion { get; set; } = [];
    }

    public static class CreditNoteEmailTracking
    {
        public static async Task<CreditNoteEmailState> RecordAsync(
            SalesInvoiceDbContext context,
            int creditNoteId,
            DateTime sentAtUtc,
            CancellationToken cancellationToken)
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var updated = await context.SalesCreditNotes
                .Where(creditNote => creditNote.Id == creditNoteId)
                .ExecuteUpdateAsync(update => update.SetProperty(creditNote => creditNote.EmailSentAtUtc, sentAtUtc),
                    cancellationToken);
            if (updated != 1)
            {
                throw new InvalidOperationException(
                    "The email was sent, but its credit note could not be updated. Reload before retrying.");
            }

            var state = await context.SalesCreditNotes.AsNoTracking()
                .Where(creditNote => creditNote.Id == creditNoteId)
                .Select(creditNote => new CreditNoteEmailState
                {
                    EmailSentAtUtc = creditNote.EmailSentAtUtc!.Value,
                    RowVersion = creditNote.RowVersion
                }).SingleAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return state;
        }
    }
}
