using SparkFinance.Http;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AccountingService.API.Data;
using AccountingService.API.Models;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Database;

namespace AccountingService.API.Controllers
{
    public class AuditHistoryQuery
    {
        [MaxLength(20)]
        public string? Activity { get; set; }

        public DateTimeOffset? From { get; set; }
        public DateTimeOffset? Before { get; set; }

        [MaxLength(200)]
        public string? Search { get; set; }

        [MaxLength(100)]
        public string? Service { get; set; }

        [MaxLength(100)]
        public string? EntityType { get; set; }

        [MaxLength(200)]
        public string? EntityId { get; set; }

        [MaxLength(100)]
        public string? Branch { get; set; }

        [MaxLength(40)]
        public string? Action { get; set; }

        [MaxLength(200)]
        public string? Actor { get; set; }

        [MaxLength(100)]
        public string? ActorRole { get; set; }

        [MaxLength(200)]
        public string? RelatedTo { get; set; }

        [Range(1, int.MaxValue)]
        public int Page { get; set; } = 1;

        [Range(1, 100)]
        public int PageSize { get; set; } = 25;
    }

    [ApiController]
    [Route("api/audit-history")]
    public class AuditHistoryController : ControllerBase
    {
        private readonly AccountingDbContext _context;
        private readonly IAccountingPageAccess _access;
        private readonly ILogger<AuditHistoryController> _logger;

        private sealed class AuditActorName
        {
            public Guid UserId { get; set; }
            public string Name { get; set; } = "";
        }

        private sealed class AuditActorRole
        {
            public Guid UserId { get; set; }
            public string Role { get; set; } = "";
        }

        private async Task<Dictionary<string, string>> ActorNamesAsync(
            IEnumerable<string> actors,
            CancellationToken cancellationToken)
        {
            var userIds = actors.Where(actor => Guid.TryParse(actor, out _))
                .Select(Guid.Parse).Distinct().ToArray();
            if (userIds.Length == 0)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var userQuery = _context.Database.IsFinanceMySql()
                ? "SELECT UserId, Name FROM security__Users"
                : "SELECT UserId, Name FROM security.Users";
            var users = await _context.Database.SqlQueryRaw<AuditActorName>(userQuery)
                .Where(user => userIds.Contains(user.UserId))
                .ToListAsync(cancellationToken);

            return users.ToDictionary(
                user => user.UserId.ToString(),
                user => user.Name,
                StringComparer.OrdinalIgnoreCase);
        }

        private async Task<IQueryable<AuditEvent>> FilterRoleAsync(
            IQueryable<AuditEvent> rows,
            string? actorRole,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(actorRole))
            {
                return rows;
            }

            var userQuery = _context.Database.IsFinanceMySql()
                ? "SELECT users.UserId, roles.Role FROM security__Users AS users INNER JOIN security__Roles AS roles ON roles.RoleId = users.RoleId"
                : "SELECT users.UserId, roles.Role FROM security.Users AS users INNER JOIN security.Roles AS roles ON roles.RoleId = users.RoleId";
            var userIds = await _context.Database.SqlQueryRaw<AuditActorRole>(userQuery)
                .Where(user => user.Role == actorRole)
                .Select(user => user.UserId)
                .ToListAsync(cancellationToken);
            var actors = userIds.Select(userId => userId.ToString()).ToArray();

            return rows.Where(row => actors.Contains(row.Actor));
        }

        private static string? RelatedTo(AuditEvent row)
        {
            foreach (var snapshot in new[] { row.AfterJson, row.BeforeJson })
            {
                if (string.IsNullOrWhiteSpace(snapshot))
                {
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(snapshot);
                    var fields = row.EntityType is "Client" or "Vendor"
                        ? new[] { "Name", "CompanyName" }
                        : new[] { "ClientName", "VendorName", "Supplier" };
                    foreach (var field in fields)
                    {
                        if (document.RootElement.TryGetProperty(field, out var name) &&
                            name.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(name.GetString()))
                        {
                            return name.GetString();
                        }
                    }
                }
                catch (JsonException)
                {
                    // Keep historical entries readable when an older payload is malformed.
                }
            }

            return null;
        }
        public AuditHistoryController(
            AccountingDbContext context,
            IAccountingPageAccess access,
            ILogger<AuditHistoryController> logger
        )
        {
            _context = context;
            _access = access;
            _logger = logger;
        }

        private async Task<IActionResult> Handle(Func<Task<IActionResult>> action)
        {
            LedgerAccess access;
            try
            {
                access = await _access.GetAsync(Request, "settings.audit", HttpContext.RequestAborted);
            }
            catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Audit History access verification failed.");
                return StatusCode(503, new { message = "Access verification is unavailable. Please retry." });
            }

            if (access.Status != 200)
            {
                return StatusCode(access.Status, new { message = "Sign in to access Audit History." });
            }

            var exporting = HttpContext.Request.Path.Value?.EndsWith("/export", StringComparison.OrdinalIgnoreCase) == true;
            if (!access.IsAdmin &&
                (exporting ? access.ExportableCompanyIds.Count : access.CompanyIds.Count) == 0)
            {
                return StatusCode(403, new { message = "Your role does not have this Audit History action." });
            }

            HttpContext.Items[typeof(AuditHistoryController)] = access;

            try
            {
                return await action();
            }
            catch (ValidationException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception cancellationException)
                when (RequestCancellation.IsCancellation(
                    cancellationException,
                    HttpContext?.RequestAborted ?? CancellationToken.None))
            {
                return StatusCode(499);
            }
            catch (SqlException exception)
            {
                _logger.LogError(exception, "Audit history database request failed.");
                return Problem(
                    statusCode: 503,
                    title: exception.Number == 208 ? "Audit History database setup is pending. Apply AddAuditHistory first." : "Audit history is unavailable. Check the finance database."
                );
            }
        }

        private IQueryable<AuditEvent> Filter(AuditHistoryQuery query)
        {
            if (query.From.HasValue && query.Before.HasValue && query.From >= query.Before)
            {
                throw new ValidationException("Choose a valid date range; From must be on or before To.");
            }

            var rows = AuditActivityFilter.Apply(_context, query.Activity);
            var access = (LedgerAccess)HttpContext.Items[typeof(AuditHistoryController)]!;
            var exporting = HttpContext.Request.Path.Value?.EndsWith(
                "/export", StringComparison.OrdinalIgnoreCase) == true;
            rows = ScopeRows(rows, access, exporting);
            if (query.From.HasValue)
            {
                rows = rows.Where(row => row.AtUtc >= query.From.Value);
            }

            if (query.Before.HasValue)
            {
                rows = rows.Where(row => row.AtUtc < query.Before.Value);
            }

            if (!string.IsNullOrWhiteSpace(query.Service))
            {
                rows = rows.Where(row => row.Service == query.Service);
            }

            if (!string.IsNullOrWhiteSpace(query.EntityType))
            {
                rows = rows.Where(row => row.EntityType == query.EntityType);
            }

            if (!string.IsNullOrWhiteSpace(query.EntityId))
            {
                rows = rows.Where(row => row.EntityId == query.EntityId);
            }

            if (!string.IsNullOrWhiteSpace(query.Branch))
            {
                rows = rows.Where(row => row.Branch == query.Branch);
            }

            if (!string.IsNullOrWhiteSpace(query.Action))
            {
                rows = rows.Where(row => row.Action == query.Action);
            }

            if (!string.IsNullOrWhiteSpace(query.Actor))
            {
                rows = rows.Where(row => row.Actor == query.Actor);
            }

            if (!string.IsNullOrWhiteSpace(query.RelatedTo))
            {
                var relatedTo = query.RelatedTo.Trim();
                rows = rows.Where(row =>
                    (row.AfterJson != null && row.AfterJson.Contains(relatedTo)) ||
                    (row.BeforeJson != null && row.BeforeJson.Contains(relatedTo)));
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                var search = query.Search.Trim();
                rows = rows.Where(row => row.EntityType.Contains(search) || row.EntityId.Contains(search) || row.Actor.Contains(search) || row.Action.Contains(search) || row.Service.Contains(search) || (row.Branch != null && row.Branch.Contains(search)) || (row.AfterJson != null && row.AfterJson.Contains(search)) || (row.BeforeJson != null && row.BeforeJson.Contains(search)));
            }

            return rows;
        }

        private IQueryable<AuditEvent> ScopeRows(
            IQueryable<AuditEvent> rows,
            LedgerAccess access,
            bool exporting)
        {
            if (access.IsAdmin)
            {
                return rows;
            }

            var companies = exporting
                ? access.ExportableCompanyIds.ToArray()
                : access.CompanyIds.ToArray();
            var branches = _context.Set<LedgerBranchAccessLookup>().AsNoTracking();
            var allowedBranches = branches
                .Where(branch => branch.AccountingCompanyId.HasValue &&
                    companies.Contains(branch.AccountingCompanyId.Value) &&
                    !branches.Any(other => other.Name == branch.Name && other.Id != branch.Id))
                .Select(branch => branch.Name);

            return rows.Where(row =>
                row.Branch != null
                    ? allowedBranches.Contains(row.Branch)
                    : row.CompanyId.HasValue && companies.Contains(row.CompanyId.Value));
        }

        [HttpGet]
        public Task<IActionResult> Get(
            [FromQuery] AuditHistoryQuery query,
            CancellationToken cancellationToken
        ) => Handle(async () =>
        {
            var rows = await FilterRoleAsync(Filter(query), query.ActorRole, cancellationToken);
            var total = await rows.CountAsync(cancellationToken);
            var skip = ((long)query.Page - 1) * query.PageSize;
            if (skip > int.MaxValue)
            {
                throw new ValidationException("Page is too large.");
            }

            var data = await rows.OrderByDescending(row => row.Id).Skip((int)skip).Take(query.PageSize).ToListAsync(cancellationToken);
            var actorNames = await ActorNamesAsync(data.Select(row => row.Actor), cancellationToken);
            return Ok(new
            {
                data = data.Select(row => new
                {
                    row.Id,
                    row.AtUtc,
                    row.Service,
                    row.EntityType,
                    row.EntityId,
                    row.Action,
                    row.Actor,
                    actorName = actorNames.GetValueOrDefault(row.Actor),
                    row.ActorKind,
                    row.Branch,
                    row.CompanyId,
                    row.CorrelationId,
                    row.BeforeJson,
                    row.AfterJson,
                    relatedTo = RelatedTo(row)
                }),
                total,
                query.Page,
                query.PageSize
            });
        });
        [HttpGet("lookups")]
        public Task<IActionResult> Lookups([FromQuery] string? activity, CancellationToken cancellationToken) => Handle(async () =>
        {
            var rows = AuditActivityFilter.Apply(_context, activity);
            var access = (LedgerAccess)HttpContext.Items[typeof(AuditHistoryController)]!;
            rows = ScopeRows(rows, access, false);
            var branchSql = _context.Database.IsFinanceMySql()
                ? "SELECT Name AS Value FROM amnikon__Branches"
                : "SELECT Name AS Value FROM amnikon.Branches";
            var savedBranches = access.IsAdmin
                ? await _context.Database
                    .SqlQueryRaw<string>(branchSql)
                    .ToListAsync(cancellationToken)
                : [];
            var metadata = await rows.Select(row => new
            {
                row.Service,
                row.EntityType,
                row.Action,
                row.Branch
            }).Distinct().ToListAsync(cancellationToken);
            var recordedBranches = metadata.Where(row => row.Branch != null)
                .Select(row => row.Branch!);
            var rolesSql = _context.Database.IsFinanceMySql()
                ? "SELECT Role AS Value FROM security__Roles WHERE Status = 'Active'"
                : "SELECT Role AS Value FROM security.Roles WHERE Status = 'Active'";
            var roles = await _context.Database.SqlQueryRaw<string>(rolesSql)
                .Order()
                .ToListAsync(cancellationToken);

            return Ok(new
            {
                services = metadata.Select(row => row.Service).Distinct().Order().ToArray(),
                entityTypes = metadata.Select(row => row.EntityType).Distinct().Order().ToArray(),
                actions = metadata.Select(row => row.Action).Distinct().Order().ToArray(),
                roles,
                canExport = access.IsAdmin || access.ExportableCompanyIds.Count > 0,
                branches = savedBranches.Concat(recordedBranches)
                    .Where(branch => !string.IsNullOrWhiteSpace(branch))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray()
            });
        });
        [HttpGet("export")]
        public Task<IActionResult> Export(
            [FromQuery] AuditHistoryQuery query,
            CancellationToken cancellationToken
        ) => Handle(async () =>
        {
            var filteredRows = await FilterRoleAsync(Filter(query), query.ActorRole, cancellationToken);
            var rows = await filteredRows.OrderByDescending(row => row.Id).Take(10001).ToListAsync(cancellationToken);
            if (rows.Count > 10000)
            {
                throw new ValidationException("Narrow your filters to export up to 10,000 audit events at a time.");
            }

            var actorNames = await ActorNamesAsync(rows.Select(row => row.Actor), cancellationToken);

            string Cell(string? text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
            string Safe(string? value)
            {
                var text = value ?? "";
                if (text.TrimStart().Length > 0 && "=+@-".Contains(text.TrimStart()[0]))
                {
                    text = "'" + text;
                }

                return Cell(text);
            }

            var csv = new StringBuilder("\uFEFFTime (UTC),Service,Record,Record ID,Action,Actor,Actor name,Identity type,Branch,Related to,Before,After\r\n");
            foreach (var row in rows)
            {
                csv.AppendLine(string.Join(
                ",",
                new[] { row.AtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), row.Service, row.EntityType, row.EntityId, row.Action, row.Actor, actorNames.GetValueOrDefault(row.Actor), row.ActorKind, row.Branch, RelatedTo(row), row.BeforeJson, row.AfterJson }.Select(Safe)
            ));
            }

            return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv;charset=utf-8", "audit-history.csv");
        });
    }
}
