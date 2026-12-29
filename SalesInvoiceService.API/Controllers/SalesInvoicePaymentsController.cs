using SparkFinance.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Services;

namespace SalesInvoiceService.API.Controllers
{
    [ApiController]
    [Route("api/sales-invoices/{salesInvoiceId:int}/payments")]
    public class SalesInvoicePaymentsController : ControllerBase
    {
        private readonly ISalesInvoicePaymentService _paymentService;

        public SalesInvoicePaymentsController(
            ISalesInvoicePaymentService paymentService)
        {
            _paymentService = paymentService;
        }

        [HttpPost]
        [SalesDocumentAccess("/sales/payments", "create")]
        public async Task<IActionResult> Create(
            int salesInvoiceId,
            [FromBody] CreateSalesInvoicePaymentDto dto,
            CancellationToken cancellationToken)
        {
            try
            {
                var payment = await _paymentService.CreateAsync(
                    salesInvoiceId,
                    dto,
                    cancellationToken);

                return Ok(payment);
            }
            catch (KeyNotFoundException exception)
            {
                return NotFound(new
                {
                    message = exception.Message
                });
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new
                {
                    message = exception.Message
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }

        [HttpGet]
        [SalesDocumentAccess("/sales/payments")]
        public async Task<IActionResult> GetSummary(
            int salesInvoiceId,
            CancellationToken cancellationToken)
        {
            try
            {
                var summary = await _paymentService.GetSummaryAsync(
                    salesInvoiceId,
                    cancellationToken);

                if (summary == null)
                {
                    return NotFound(new
                    {
                        message = "Invoice not found."
                    });
                }

                return Ok(summary);
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new
                {
                    message = exception.Message
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }

        [HttpGet("receiving-bank")]
        public async Task<IActionResult> GetReceivingBank(
            int salesInvoiceId,
            [FromServices] SalesInvoiceDbContext context,
            [FromServices] FinanceCompanyAccess access,
            CancellationToken cancellationToken)
        {
            var scope = await access.GetAsync(Request, "/sales/payments", cancellationToken);
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            var branch = await context.SalesInvoices
                .AsNoTracking()
                .Where(invoice => invoice.Id == salesInvoiceId)
                .Select(invoice => invoice.Branch)
                .SingleOrDefaultAsync(cancellationToken);

            if (branch == null || !scope.Allows(branch))
            {
                return NotFound();
            }

            try
            {
                return Ok(await InvoiceReceivingBankResolver.ResolveAsync(
                    context, branch, cancellationToken));
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new { message = exception.Message });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }
    }
}
