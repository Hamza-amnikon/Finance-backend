using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using AccountingService.API.Data;
using AccountingService.API.DTOs;
using AccountingService.API.Models;
using Microsoft.EntityFrameworkCore;

namespace AccountingService.API.Services
{
    public class PaymentMadeReversalService
    {
        private readonly AccountingDbContext _context;
        private readonly IJournalEntryService _journals;

        public PaymentMadeReversalService(
            AccountingDbContext context,
            IJournalEntryService journals)
        {
            _context = context;
            _journals = journals;
        }

        public async Task<object> ReverseAsync(
            int paymentId,
            CancellationToken cancellationToken)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

            var status = await _context.Database.SqlQuery<string>($"""
                SELECT [Status] AS [Value]
                FROM [purchases].[PaymentsMade] WITH (UPDLOCK, HOLDLOCK)
                WHERE [Id] = {paymentId}
                """).SingleOrDefaultAsync(cancellationToken);

            if (status != "Voided")
            {
                throw new ValidationException(
                    "Only a voided vendor payment can reverse its accounting entry.");
            }

            var sourceId = paymentId.ToString(CultureInfo.InvariantCulture);
            var original = await _context.JournalEntries
                .Where(row =>
                    row.Source == JournalEntrySource.PaymentMade &&
                    row.SourceDocumentId == sourceId)
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new ValidationException(
                    "The vendor payment accounting entry was not found.");

            var existing = await _context.JournalEntries
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.ReversalOfJournalEntryId == original.Id,
                    cancellationToken);

            if (existing != null)
            {
                if (existing.Status != JournalEntryStatus.Posted ||
                    original.Status != JournalEntryStatus.Reversed)
                {
                    throw new ValidationException(
                        "The vendor payment reversal requires accounting review.");
                }

                await transaction.CommitAsync(cancellationToken);

                return new
                {
                    journalEntryId = existing.Id,
                    status = "Reversed",
                    alreadyExisted = true
                };
            }

            var reversal = await _journals.ReverseAsync(
                original.Id,
                original.CompanyId,
                new JournalEntryActionDto
                {
                    RowVersion = Convert.ToBase64String(original.RowVersion),
                    Reason = "Automatic reversal for voided vendor payment " +
                        original.SourceDocumentNumber
                },
                cancellationToken)
                ?? throw new ValidationException(
                    "The vendor payment accounting entry could not be reversed.");

            await transaction.CommitAsync(cancellationToken);

            return new
            {
                journalEntryId = reversal.Id,
                status = "Reversed",
                alreadyExisted = false
            };
        }
    }
}
