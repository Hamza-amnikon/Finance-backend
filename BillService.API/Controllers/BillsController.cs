using SparkFinance.Database;
using SparkFinance.Http;
using System.ComponentModel.DataAnnotations;
using BillService.API.Data;
using BillService.API.DTOs;
using BillService.API.Models;
using BillService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BillService.API.Controllers
{
    [ApiController]
    [Route("api/bills")]
    public class BillsController : ControllerBase
    {
        private readonly IBillService _service;
        private readonly BillDbContext _context;
        private readonly IBillConversionService _conversionService;
        private readonly FinanceCompanyAccess _access;
        private readonly ILogger<BillsController> _logger;

        public BillsController(
            IBillService service,
            BillDbContext context,
            IBillConversionService conversionService,
            FinanceCompanyAccess access,
            ILogger<BillsController> logger)
        {
            _service = service;
            _context = context;
            _conversionService = conversionService;
            _access = access;
            _logger = logger;
        }

        [HttpGet]
        [FinanceBranchRead("/purchases/bills")]
        public Task<IActionResult> GetPaged(
            [FromQuery] BillQueryDto query,
            CancellationToken cancellationToken)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                Response.Headers.CacheControl = "no-store";
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                query.AllowedBranches = scope.Branches;
                var result = await _service.GetPagedAsync(
                    query,
                    cancellationToken);

                return Ok(new
                {
                    data = result.Data,
                    total = result.Total,
                    page = query.Page,
                    pageSize = query.PageSize
                });
            }, cancellationToken);
        }

        [HttpGet("{id:int}")]
        [FinanceBranchRead("/purchases/bills", detail: true)]
        public Task<IActionResult> GetById(
            [Range(1, int.MaxValue)] int id,
            CancellationToken cancellationToken)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                Response.Headers.CacheControl = "no-store";
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var bill = await _service.GetByIdAsync(
                    id,
                    cancellationToken);

                if (bill == null || !scope.Allows(bill.Branch))
                {
                    return NotFound(new
                    {
                        message = "Bill not found."
                    });
                }

                bill.DocumentProfile = await GetDocumentProfileAsync(
                    bill.Branch,
                    cancellationToken);
                return Ok(bill);
            }, cancellationToken);
        }

        [HttpGet("document-profile")]
        [FinanceBranchRead("/purchases/bills")]
        public async Task<IActionResult> DocumentProfile(
            [FromQuery] string branch,
            CancellationToken cancellationToken)
        {
            var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
            Response.Headers.CacheControl = "no-store";
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            if (string.IsNullOrWhiteSpace(branch) || !scope.Allows(branch))
            {
                return StatusCode(403);
            }

            var profile = await GetDocumentProfileAsync(branch, cancellationToken);
            return profile == null ? NotFound() : Ok(profile);
        }

        private Task<BillDocumentProfileDto?> GetDocumentProfileAsync(
            string branch,
            CancellationToken cancellationToken)
        {
            return _context.Branches.AsNoTracking()
                .Where(row => row.Name == branch && row.IsActive)
                .Select(row => new BillDocumentProfileDto
                {
                    CompanyName = row.CompanyName == "" ? row.Name : row.CompanyName,
                    Address = row.Address,
                    CompanyRegistrationNumber = row.CompanyRegistrationNumber,
                    TaxRegistrationNumber = row.TaxRegistrationNumber,
                    Phone = row.Phone,
                    Email = row.Email,
                    CountryCode = row.CountryCode
                })
                .FirstOrDefaultAsync(cancellationToken);
        }

        [HttpGet("account-choices")]
        public async Task<IActionResult> AccountChoices(
            [FromQuery] string branch,
            CancellationToken cancellationToken)
        {
            var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
            Response.Headers.CacheControl = "no-store";
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            if (string.IsNullOrWhiteSpace(branch) || !scope.Allows(branch))
            {
                return StatusCode(403);
            }

            var accountingCompanyId = await _context.Branches.AsNoTracking()
                .Where(row => row.Name == branch && row.IsActive)
                .Select(row => row.AccountingCompanyId)
                .SingleOrDefaultAsync(cancellationToken);
            if (!accountingCompanyId.HasValue)
            {
                return Conflict(new { message = "Link this branch to an accounting company." });
            }

            var accounts = await _context.Database.SqlQuery<BillAccountChoice>($"""
                SELECT [Id], [Code], [Name]
                FROM [accounting].[Accounts]
                WHERE [CompanyId] = {accountingCompanyId.Value}
                    AND [Type] IN (N'Expense', N'Asset')
                    AND [IsActive] = 1
                    AND [IsPostingAccount] = 1
                ORDER BY [Code]
                """).ToListAsync(cancellationToken);

            return Ok(accounts);
        }

        [HttpPost("{id:int}/email")]
        public async Task<IActionResult> Email(
            [Range(1, int.MaxValue)] int id,
            [FromServices] BillEmailService emailService,
            CancellationToken cancellationToken)
        {
            var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            var bill = await _service.GetByIdAsync(id, cancellationToken);
            if (bill == null || !scope.Allows(bill.Branch))
            {
                return NotFound(new { message = "Bill not found." });
            }

            if (!scope.AllowsAction(bill.Branch, scope.ExportableBranches))
            {
                return StatusCode(403);
            }

            if (bill.Status != BillStatus.Issued || string.IsNullOrWhiteSpace(bill.BillNumber))
            {
                return Conflict(new { message = "Only an issued bill can be emailed." });
            }

            var vendor = await _context.Vendors.AsNoTracking()
                .Where(row => row.Id == bill.VendorId && row.Branch == bill.Branch)
                .Select(row => new { row.Email })
                .FirstOrDefaultAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(vendor?.Email))
            {
                return UnprocessableEntity(new
                {
                    message = "This vendor has no saved email address. Add one to the vendor record first."
                });
            }

            var branch = await _context.Branches.AsNoTracking()
                .FirstOrDefaultAsync(row => row.Name == bill.Branch && row.IsActive, cancellationToken);
            if (branch == null)
            {
                return Conflict(new { message = "The bill branch is unavailable." });
            }

            try
            {
                await emailService.SendAsync(
                    bill, branch, vendor.Email, scope.ActorId, cancellationToken);
                return Ok(new { message = "Bill emailed to the vendor's saved email address." });
            }
            catch (FormatException)
            {
                return UnprocessableEntity(new { message = "The vendor's saved email address is invalid." });
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new { message = exception.Message });
            }
            catch (MailKit.Security.AuthenticationException)
            {
                return Problem(statusCode: 503, title: "Bill email authentication failed.");
            }
            catch (MailKit.CommandException)
            {
                return Problem(statusCode: 503, title: "The mail server rejected the bill email.");
            }
            catch (MailKit.ProtocolException)
            {
                return Problem(statusCode: 503, title: "The mail server could not complete the request.");
            }
            catch (Exception exception) when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }

        [HttpGet("from-purchase-order/{purchaseOrderId:int:min(1)}")]
        [FinanceBranchRead("/purchases/bills")]
        public Task<IActionResult> GetByPurchaseOrder(
            int purchaseOrderId,
            CancellationToken cancellationToken)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(
                    Request,
                    "/purchases/bills",
                    cancellationToken);

                Response.Headers.CacheControl = "no-store";

                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var branch = await _context.Database.SqlQuery<string>($"""
                    SELECT [Branch] AS [Value]
                    FROM [purchases].[PurchaseOrders]
                    WHERE [Id] = {purchaseOrderId}
                    """).SingleOrDefaultAsync(cancellationToken);

                if (branch == null || !scope.Allows(branch))
                {
                    return NotFound();
                }

                var bill = await _context.Bills
                    .AsNoTracking()
                    .Where(row => row.SourcePurchaseOrderId == purchaseOrderId)
                    .Select(row => new
                    {
                        row.Id,
                        row.Status
                    })
                    .SingleOrDefaultAsync(cancellationToken);

                return Ok(bill);
            }, cancellationToken);
        }

        [HttpPost]
        public Task<IActionResult> Create(
            [FromBody] CreateBillDto dto,
            CancellationToken cancellationToken)
        {
            return HandleSaveAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (!scope.AllowsAction(dto.Branch, scope.CreatableBranches))
                {
                    return StatusCode(scope.Status == 200 ? 403 : scope.Status);
                }

                var bill = await _service.CreateAsync(
                    dto,
                    cancellationToken);

                return CreatedAtAction(
                    nameof(GetById),
                    new
                    {
                        id = bill.Id
                    },
                    bill);
            }, cancellationToken);
        }

        [HttpPost("preview")]
        public Task<IActionResult> Preview(
            [FromBody] BillFieldsDto dto,
            CancellationToken cancellationToken)
        {
            return HandleSaveAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (!scope.AllowsAction(dto.Branch, scope.CreatableBranches) &&
                    !scope.AllowsAction(dto.Branch, scope.EditableBranches))
                {
                    return StatusCode(scope.Status == 200 ? 403 : scope.Status);
                }

                var bill = await _service.PreviewAsync(
                    dto,
                    cancellationToken);

                return Ok(bill);
            }, cancellationToken);
        }

        [HttpPut("{id:int}")]
        public Task<IActionResult> Update(
            [Range(1, int.MaxValue)] int id,
            [FromBody] UpdateBillDto dto,
            CancellationToken cancellationToken)
        {
            return HandleSaveAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var existing = await _service.GetByIdAsync(id, cancellationToken);
                if (existing == null || !scope.Allows(existing.Branch))
                {
                    return NotFound();
                }

                if (!scope.AllowsAction(existing.Branch, scope.EditableBranches) ||
                    !scope.AllowsAction(dto.Branch, scope.EditableBranches))
                {
                    return StatusCode(403);
                }

                var bill = await _service.UpdateAsync(
                    id,
                    dto,
                    cancellationToken);

                if (bill == null)
                {
                    return NotFound(new
                    {
                        message = "Bill not found."
                    });
                }

                return Ok(bill);
            }, cancellationToken);
        }

        [HttpPost("{id:int}/issue")]
        public Task<IActionResult> Issue(
            [Range(1, int.MaxValue)] int id,
            [FromBody] BillActionDto dto,
            CancellationToken cancellationToken)
        {
            return HandleSaveAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var existing = await _service.GetByIdAsync(id, cancellationToken);
                if (existing == null || !scope.Allows(existing.Branch))
                {
                    return NotFound();
                }

                if (!scope.AllowsAction(existing.Branch, scope.IssuableBranches))
                {
                    return StatusCode(403);
                }

                var bill = await _service.ChangeStatusAsync(
                    id,
                    BillStatus.Issued,
                    dto.RowVersion,
                    cancellationToken,
                    dto);

                if (bill == null)
                {
                    return NotFound(new
                    {
                        message = "Bill not found."
                    });
                }

                return Ok(bill);
            }, cancellationToken);
        }

        [HttpPost("{id:int}/cancel")]
        public Task<IActionResult> Cancel(
            [Range(1, int.MaxValue)] int id,
            [FromBody] BillActionDto dto,
            CancellationToken cancellationToken)
        {
            return HandleSaveAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var existing = await _service.GetByIdAsync(id, cancellationToken);
                if (existing == null || !scope.Allows(existing.Branch))
                {
                    return NotFound();
                }

                if (!scope.AllowsAction(existing.Branch, scope.CancellableBranches))
                {
                    return StatusCode(403);
                }

                var bill = await _service.ChangeStatusAsync(
                    id,
                    BillStatus.Cancelled,
                    dto.RowVersion,
                    cancellationToken);

                if (bill == null)
                {
                    return NotFound(new
                    {
                        message = "Bill not found."
                    });
                }

                return Ok(bill);
            }, cancellationToken);
        }

        [HttpPost("from-purchase-order/{purchaseOrderId:int}")]
        public Task<IActionResult> ConvertPurchaseOrder(
            [Range(1, int.MaxValue)] int purchaseOrderId,
            [FromBody] ConvertPurchaseOrderDto dto,
            CancellationToken cancellationToken)
        {
            return HandleSaveAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var branch = await _context.Database.SqlQuery<string>($"""
                    SELECT [Branch] AS [Value]
                    FROM [purchases].[PurchaseOrders]
                    WHERE [Id] = {purchaseOrderId}
                    """).SingleOrDefaultAsync(cancellationToken);

                if (branch == null || !scope.Allows(branch))
                {
                    return NotFound();
                }

                if (!scope.AllowsAction(branch, scope.CreatableBranches))
                {
                    return StatusCode(403);
                }

                var bill = await _conversionService.ConvertAsync(
                    purchaseOrderId,
                    dto.RowVersion,
                    cancellationToken);

                if (bill == null)
                {
                    return NotFound(new
                    {
                        message = "Purchase bill not found."
                    });
                }

                return Ok(bill);
            }, cancellationToken);
        }

        [HttpGet("summary")]
        public Task<IActionResult> Summary(
            CancellationToken cancellationToken)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var bills = _context.Bills.AsNoTracking();
                if (scope.Branches != null)
                {
                    bills = bills.Where(bill => scope.Branches.Contains(bill.Branch));
                }

                var groups = await bills
                    .GroupBy(bill => bill.Status)
                    .Select(group => new
                    {
                        Status = group.Key,
                        Count = group.Count()
                    })
                    .ToListAsync(cancellationToken);

                return Ok(new
                {
                    total = groups.Sum(group => group.Count),
                    draft = groups.Where(group => group.Status == BillStatus.Draft)
                        .Sum(group => group.Count),
                    issued = groups.Where(group => group.Status == BillStatus.Issued)
                        .Sum(group => group.Count),
                    cancelled = groups.Where(group => group.Status == BillStatus.Cancelled)
                        .Sum(group => group.Count)
                });
            }, cancellationToken);
        }

        [HttpGet("lookups/vendors")]
        public Task<IActionResult> Vendors(
            CancellationToken cancellationToken,
            [FromQuery, Range(1, int.MaxValue)] int page = 1,
            [FromQuery, Range(1, 100)] int pageSize = 50,
            [FromQuery, MaxLength(200)] string? search = null)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var query = _context.Vendors
                    .AsNoTracking()
                    .Where(vendor => vendor.IsActive);

                if (scope.Branches != null)
                {
                    query = query.Where(vendor => scope.Branches.Contains(vendor.Branch));
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var value = search.Trim();

                    query = query.Where(vendor =>
                        vendor.Name.Contains(value) ||
                        vendor.CompanyName.Contains(value));
                }

                var total = await query.CountAsync(cancellationToken);
                var offset = ((long)page - 1) * pageSize;
                var vendors = offset >= total
                    ? new List<PurchaseVendorLookup>()
                    : await query
                        .OrderBy(vendor => vendor.Name)
                        .ThenBy(vendor => vendor.Id)
                        .Skip((int)offset)
                        .Take(pageSize)
                        .ToListAsync(cancellationToken);

                return Ok(new
                {
                    data = vendors,
                    total,
                    page,
                    pageSize
                });
            }, cancellationToken);
        }

        [HttpGet("lookups/currencies")]
        public Task<IActionResult> Currencies(
            CancellationToken cancellationToken)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var currencies = await _context.Currencies
                    .AsNoTracking()
                    .Where(currency => currency.IsActive)
                    .OrderBy(currency => currency.CurrencyCode)
                    .ToListAsync(cancellationToken);

                return Ok(currencies);
            }, cancellationToken);
        }

        [HttpGet("lookups/branches")]
        public Task<IActionResult> Branches(
            CancellationToken cancellationToken)
        {
            return HandleReadAsync(async () =>
            {
                var scope = await _access.GetAsync(Request, "/purchases/bills", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var branchQuery = _context.Branches
                    .AsNoTracking()
                    .Where(branch => branch.IsActive);

                if (scope.Branches != null)
                {
                    branchQuery = branchQuery.Where(branch => scope.Branches.Contains(branch.Name));
                }

                var branches = await branchQuery
                    .OrderBy(branch => branch.Name)
                    .ToListAsync(cancellationToken);

                return Ok(branches);
            }, cancellationToken);
        }

        private async Task<IActionResult> HandleReadAsync(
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
            catch (ValidationException exception)
            {
                return BadRequest(new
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
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new
                {
                    message = "This bill changed. Refresh it before trying again."
                });
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new
                {
                    message = exception.Message
                });
            }
            catch (HttpRequestException)
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new
                    {
                        message =
                            "A required finance service is unavailable. " +
                            "The bill status may already be saved. Refresh it, then retry the same issue or cancellation action to complete accounting."
                    });
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                return StatusCode(
                    StatusCodes.Status504GatewayTimeout,
                    new
                    {
                        message =
                            "A required finance service took too long to respond. Refresh the bill and retry the same issue or cancellation action."
                    });
            }
            catch (DbUpdateException exception)
                when (DatabaseErrors.IsDuplicateKey(exception))
            {
                return Conflict(new
                {
                    message = "This vendor invoice number or source order is already recorded. Refresh and review the existing bill."
                });
            }
            catch (DbUpdateException exception)
            {
                _logger.LogError(
                    exception,
                    "Unable to save bill.");

                return Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "Unable to save bill changes.");
            }
            catch (SqlException exception)
            {
                _logger.LogError(
                    exception,
                    "Bill database unavailable.");

                return Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Bill database is temporarily unavailable.");
            }
        }

        private async Task<IActionResult> HandleSaveAsync(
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
            catch (ValidationException exception)
            {
                return BadRequest(new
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
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new
                {
                    message = "This bill changed. Refresh it before trying again."
                });
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new
                {
                    message = exception.Message
                });
            }
            catch (HttpRequestException)
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new
                    {
                        message =
                            "A required finance service is unavailable. " +
                            "The bill status may already be saved. Refresh it, then retry the same issue or cancellation action to complete accounting."
                    });
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                return StatusCode(
                    StatusCodes.Status504GatewayTimeout,
                    new
                    {
                        message =
                            "A required finance service took too long to respond. Refresh the bill and retry the same issue or cancellation action."
                    });
            }
            catch (DbUpdateException exception)
                when (DatabaseErrors.IsDuplicateKey(exception))
            {
                return Conflict(new
                {
                    message = "This vendor invoice number or source order is already recorded. Refresh and review the existing bill."
                });
            }
            catch (DbUpdateException exception)
            {
                _logger.LogError(
                    exception,
                    "Unable to save bill.");

                return Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "Unable to save bill changes.");
            }
            catch (SqlException exception)
            {
                _logger.LogError(
                    exception,
                    "Bill database unavailable.");

                return Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Bill database is temporarily unavailable.");
            }
        }
    }
}
