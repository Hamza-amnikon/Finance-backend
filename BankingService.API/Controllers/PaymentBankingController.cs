using BankingService.API.Data;
using BankingService.API.DTOs;
using BankingService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Database;
using SparkFinance.Http;

namespace BankingService.API.Controllers
{
    [ApiController]
    [Route("api/bank-transactions/payment-sync")]
    [FinancePageAccess("/banking/transactions")]
    public class PaymentBankingController : ControllerBase
    {
        private readonly BankingDbContext _context;

        private readonly PaymentBankingService _service;

        public PaymentBankingController(
            BankingDbContext context,
            PaymentBankingService service)
        {
            _context = context;
            _service = service;
        }

        [HttpGet]
        public async Task<IActionResult> GetAsync(
            CancellationToken cancellationToken)
        {
            var scope = FinancePageAccessFilter.Scope(HttpContext);
            var issues =
                await _context.PaymentBankingLinks
                    .AsNoTracking()
                    .Where(row => scope.Branches == null || scope.Branches.Contains(row.Branch))
                    .Where(row =>
                        row.State == "NeedsReview" ||
                        row.AccountingState == "NeedsReview" ||
                        (
                            row.State == "Draft" &&
                            row.Message != ""
                        ) ||
                        (
                            (
                                row.State == "Posted" ||
                                row.State == "NoBank"
                            ) &&
                            (row.Source == "Received" ||
                             row.Source == "Made") &&
                            row.AccountingJournalEntryId == null &&
                            (
                                row.AccountingState == "" ||
                                row.AccountingState == "Pending"
                            )
                        ))
                    .OrderByDescending(row =>
                        row.UpdatedAtUtc)
                    .Take(25)
                    .Select(row => new
                    {
                        row.PaymentNumber,
                        row.Source,
                        row.Branch,
                        row.Currency,
                        row.Amount,
                        row.State,
                        row.Message,
                        row.BankTransactionId,
                        row.AccountingState,
                        row.AccountingMessage,
                        row.AccountingJournalEntryId
                    })
                    .ToListAsync(cancellationToken);

            var enabledFromUtc = await _context.PaymentBankingSettings.AsNoTracking()
                .Where(row => row.Id == 1).Select(row => (DateTime?)row.SourceAfterUtc)
                .SingleOrDefaultAsync(cancellationToken);

            return Ok(new
            {
                issues,
                enabledFromUtc
            });
        }

        [HttpPost("received/{paymentId:int}/resolve")]
        public async Task<IActionResult> ResolveReceivedAsync(
            int paymentId,
            ResolveReceivedPaymentDto dto,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = FinancePageAccessFilter.Scope(HttpContext);
                var receiptScope = await FinanceCompanyAccess.GetReadScopeAsync(HttpContext, "/sales/payments", cancellationToken);
                if (receiptScope.Status != 200)
                {
                    return StatusCode(receiptScope.Status);
                }
                var branch = _context.Database.IsFinanceMySql()
                    ? await _context.Database.SqlQuery<string>($"SELECT i.Branch AS Value FROM sales__SalesInvoicePayments p JOIN sales__SalesInvoices i ON i.Id = p.SalesInvoiceId WHERE p.Id = {paymentId}").SingleOrDefaultAsync(cancellationToken)
                    : await _context.Database.SqlQuery<string>($"SELECT i.Branch AS Value FROM sales.SalesInvoicePayments p JOIN sales.SalesInvoices i ON i.Id = p.SalesInvoiceId WHERE p.Id = {paymentId}").SingleOrDefaultAsync(cancellationToken);
                if (branch == null || !scope.Allows(branch) || !receiptScope.Allows(branch))
                {
                    return NotFound();
                }
                if (!scope.AllowsAction(branch, scope.EditableBranches) ||
                    !scope.AllowsAction(branch, scope.PostableBranches) ||
                    !receiptScope.AllowsAction(branch, receiptScope.EditableBranches))
                {
                    return StatusCode(403);
                }
                await _service.ResolveReceivedAsync(
                    paymentId,
                    dto,
                    cancellationToken);

                var result =
                    await _context.PaymentBankingLinks
                        .AsNoTracking()
                        .Where(row =>
                            row.Source == "Received" &&
                            row.SourcePaymentId == paymentId)
                        .Select(row => new
                        {
                            row.PaymentNumber,
                            row.State,
                            row.Message,
                            row.BankTransactionId,
                            row.AccountingState,
                            row.AccountingMessage,
                            row.AccountingJournalEntryId
                        })
                        .SingleAsync(cancellationToken);

                return Ok(result);
            }
            catch (KeyNotFoundException exception)
            {
                return NotFound(new
                {
                    message = exception.Message
                });
            }
            catch (InvalidOperationException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
        }
    }
}
