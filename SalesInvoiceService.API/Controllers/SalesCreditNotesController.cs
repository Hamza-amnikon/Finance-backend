using SparkFinance.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Services;

namespace SalesInvoiceService.API.Controllers
{
    [ApiController]
    [Route("api/sales-credit-notes")]
    [ServiceFilter(typeof(SalesCreditAccessFilter))]
    public class SalesCreditNotesController : ControllerBase
    {
        private readonly ISalesCreditNoteService _service;
        private readonly ILogger<SalesCreditNotesController> _logger;

        public SalesCreditNotesController(
            ISalesCreditNoteService service,
            ILogger<SalesCreditNotesController> logger)
        {
            _service = service;
            _logger = logger;
        }

        [HttpGet]
        public Task<IActionResult> GetPaged(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25,
            [FromQuery] string? search = null,
            [FromQuery] SalesCreditNoteStatus? status = null,
            CancellationToken cancellationToken = default,
            [FromQuery] string? branch = null)
        {
            return HandleAsync(async () =>
            {
                var scope = await GetReadScopeAsync(cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var result = await _service.GetPagedAsync(
                    page,
                    pageSize,
                    search,
                    status,
                    cancellationToken,
                    branch,
                    scope.Branches);

                return Ok(new
                {
                    data = result.Items,
                    total = result.Total,
                    page,
                    pageSize
                });
            }, cancellationToken);
        }

        [HttpGet("{id:int}")]
        [ProducesResponseType(
            typeof(SalesCreditNoteResponseDto),
            StatusCodes.Status200OK)]
        public Task<IActionResult> GetById(
            int id,
            [FromServices] ISalesInvoiceService invoiceService,
            CancellationToken cancellationToken)
        {
            return HandleAsync(async () =>
            {
                var scope = await GetReadScopeAsync(cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var creditNote = await _service.GetByIdAsync(
                    id,
                    cancellationToken);

                if (creditNote == null || !scope.Allows(creditNote.Branch))
                {
                    return NotFound(new
                    {
                        message = "Credit note not found."
                    });
                }

                var invoice = await invoiceService.GetByIdAsync(
                    creditNote.SalesInvoiceId,
                    cancellationToken);
                creditNote.Issuer = invoice?.Issuer;

                creditNote.ClientContactPerson = invoice?.ClientContactPerson;
                creditNote.ClientPhone = invoice?.ClientPhone ?? string.Empty;
                creditNote.ClientEmail = invoice?.ClientEmail ?? string.Empty;

                return Ok(creditNote);
            }, cancellationToken);
        }

        private Task<FinanceCompanyScope> GetReadScopeAsync(CancellationToken cancellationToken) =>
            FinanceCompanyAccess.GetMySqlReadScopeAsync(HttpContext, "/sales/credit-notes", cancellationToken);

        [HttpPost("{id:int}/email")]
        public async Task<IActionResult> Email(
            int id,
            [FromServices] SalesInvoiceService.API.Data.SalesInvoiceDbContext emailContext,
            [FromServices] ISalesInvoiceService invoiceService,
            [FromServices] IClientApiService clientApiService,
            [FromServices] InvoiceEmailService emailService,
            CancellationToken cancellationToken)
        {
            var scope = await GetReadScopeAsync(cancellationToken);
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            var creditNote = await _service.GetByIdAsync(id, cancellationToken);
            if (creditNote == null || !scope.Allows(creditNote.Branch))
            {
                return NotFound(new { message = "Credit note not found." });
            }

            if (!scope.AllowsAction(creditNote.Branch, scope.ExportableBranches))
            {
                return StatusCode(403, new { message = "Export access is required to email this credit note." });
            }

            if (creditNote.Status != SalesCreditNoteStatus.Issued ||
                string.IsNullOrWhiteSpace(creditNote.CreditNoteNumber))
            {
                return Conflict(new { message = "Issue the credit note before emailing it." });
            }

            try
            {
                var invoice = await invoiceService.GetByIdAsync(
                    creditNote.SalesInvoiceId,
                    cancellationToken);
                creditNote.Issuer = invoice?.Issuer;
                if (creditNote.Issuer == null)
                {
                    return Conflict(new { message = "The linked invoice company details are unavailable." });
                }

                var client = await clientApiService.GetByIdAsync(
                    creditNote.ClientId,
                    cancellationToken);
                if (client == null || client.Id != creditNote.ClientId ||
                    !string.Equals(client.Branch?.Trim(), creditNote.Branch, StringComparison.OrdinalIgnoreCase))
                {
                    return Conflict(new { message = "The client's current details do not match this credit note's branch." });
                }

                creditNote.ClientContactPerson = client.ContactPerson?.Trim() ?? string.Empty;
                creditNote.ClientPhone = client.Phone?.Trim() ?? string.Empty;
                creditNote.ClientEmail = client.Email?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(creditNote.ContactPerson))
                {
                    creditNote.ContactPerson = client?.ContactPerson?.Trim() ?? string.Empty;
                }
                if (string.IsNullOrWhiteSpace(client?.Email))
                {
                    return Conflict(new { message = "Add an email address to this client before sending the credit note." });
                }

                await emailService.SendCreditNoteAsync(
                    creditNote,
                    client.Email,
                    scope.ActorId,
                    cancellationToken);
                var emailState = await CreditNoteEmailTracking.RecordAsync(
                    emailContext,
                    id,
                    DateTime.UtcNow,
                    CancellationToken.None);
                return Ok(new
                {
                    message = "Credit note email sent.",
                    emailSentAtUtc = emailState.EmailSentAtUtc,
                    rowVersion = emailState.RowVersion
                });
            }
            catch (HttpRequestException)
            {
                return StatusCode(502, new { message = "Client details could not be loaded. Please retry." });
            }
            catch (InvalidOperationException exception)
            {
                return StatusCode(503, new { message = exception.Message });
            }
            catch (FormatException)
            {
                return Conflict(new { message = "The client's saved email address is invalid." });
            }
            catch (MailKit.Security.AuthenticationException)
            {
                return StatusCode(502, new { message = "Credit note email authentication failed. Check the SMTP credentials." });
            }
            catch (MailKit.CommandException)
            {
                return StatusCode(502, new { message = "The email provider did not accept the credit note. Check delivery before retrying." });
            }
            catch (MailKit.ProtocolException)
            {
                return StatusCode(502, new { message = "The email provider connection failed. Check delivery before retrying." });
            }
            catch (System.Net.Sockets.SocketException)
            {
                return StatusCode(502, new { message = "The email provider could not be reached." });
            }
            catch (IOException)
            {
                return StatusCode(502, new { message = "The credit note PDF could not be prepared or delivered." });
            }
        }

        [HttpPost("preview")]
        [ProducesResponseType(
            typeof(SalesCreditNoteResponseDto),
            StatusCodes.Status200OK)]
        public Task<IActionResult> Preview(
            [FromBody] CreateSalesCreditNoteDto dto,
            CancellationToken cancellationToken)
        {
            return HandleAsync(async () =>
            {
                var preview = await _service.PreviewAsync(
                    dto,
                    cancellationToken);

                return Ok(preview);
            }, cancellationToken);
        }

        [HttpPost]
        [ProducesResponseType(
            typeof(SalesCreditNoteResponseDto),
            StatusCodes.Status201Created)]
        public Task<IActionResult> Create(
            [FromBody] CreateSalesCreditNoteDto dto,
            CancellationToken cancellationToken)
        {
            return HandleAsync(async () =>
            {
                var creditNote = await _service.CreateAsync(
                    dto,
                    cancellationToken);

                return CreatedAtAction(
                    nameof(GetById),
                    new
                    {
                        id = creditNote.Id
                    },
                    creditNote);
            }, cancellationToken);
        }

        [HttpPost("{id:int}/issue")]
        [ProducesResponseType(
            typeof(SalesCreditNoteResponseDto),
            StatusCodes.Status200OK)]
        public Task<IActionResult> Issue(
            int id,
            [FromBody] IssueSalesCreditNoteDto dto,
            CancellationToken cancellationToken)
        {
            return HandleAsync(async () =>
            {
                var creditNote = await _service.IssueAsync(
                    id,
                    dto,
                    cancellationToken);

                if (creditNote == null)
                {
                    return NotFound(new
                    {
                        message = "Credit note not found."
                    });
                }

                return Ok(creditNote);
            }, cancellationToken);
        }

        [HttpPut("{id:int}")]
        [ProducesResponseType(
            typeof(SalesCreditNoteResponseDto),
            StatusCodes.Status200OK)]
        public Task<IActionResult> Update(
            int id,
            [FromBody] UpdateSalesCreditNoteDto dto,
            CancellationToken cancellationToken)
        {
            return HandleAsync(async () =>
            {
                var creditNote = await _service.UpdateAsync(
                    id,
                    dto,
                    cancellationToken);
                return creditNote == null
                    ? NotFound(new { message = "Credit note not found." })
                    : Ok(creditNote);
            }, cancellationToken);
        }

        private async Task<IActionResult> HandleAsync(
            Func<Task<IActionResult>> action,
            CancellationToken cancellationToken)
        {
            try
            {
                return await action();
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new
                {
                    message =
                        "The credit note changed. Reload it before continuing."
                });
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
            catch (SqlException exception)
            {
                _logger.LogError(
                    exception,
                    "Credit note database operation failed.");

                return StatusCode(503, new
                {
                    message =
                        "The database operation could not be completed. Retry the same request."
                });
            }
            catch (DbUpdateException exception)
            {
                _logger.LogError(
                    exception,
                    "Credit note save could not be confirmed.");

                return StatusCode(503, new
                {
                    message =
                        "The credit note save could not be confirmed. Retry the same request."
                });
            }
        }
    }
}
