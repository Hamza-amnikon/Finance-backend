using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SparkFinance.Auditing
{
    public static class FinanceAudit
    {
        public const string VerifiedActorItem = "Finance.VerifiedActorId";

        private sealed class SalesInvoiceAuditContext
        {
            public string Branch { get; set; } = "";
            public string ClientName { get; set; } = "";
        }
        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            Converters =
            {
                new JsonStringEnumConverter()
            }
        };
        // Financial facts only. Never capture file bytes, passwords, tokens, contact/address or bank-account details.
        public static readonly HashSet<string> Fields = new(StringComparer.OrdinalIgnoreCase)
        {
            "Id",
            "CompanyId",
            "AccountingCompanyId",
            "Branch",
            "Name",
            "Code",
            "Type",
            "Status",
            "IsActive",
            "Currency",
            "ReportingCurrency",
            "Country",
            "CountryCode",
            "TaxTreatment",
            "Date",
            "InvoiceDate",
            "DueDate",
            "BillDate",
            "CreditDate",
            "CreditNoteDate",
            "PaymentDate",
            "TransactionDate",
            "TransferDate",
            "StatementDate",
            "EntryDate",
            "ServicePeriodStart",
            "ServicePeriodEnd",
            "Reference",
            "InvoiceNumber",
            "BillNumber",
            "CreditNoteNumber",
            "VendorCreditNumber",
            "PaymentNumber",
            "PaymentMode",
            "EntryNumber",
            "EstimateNumber",
            "PurchaseOrderNumber",
            "ClientId",
            "ClientName",
            "VendorId",
            "VendorName",
            "Supplier",
            "Employee",
            "Category",
            "Amount",
            "IsPettyCashFunding",
            "SubTotal",
            "DiscountTotal",
            "TaxTotal",
            "GrandTotal",
            "TotalDebit",
            "TotalCredit",
            "Rate",
            "RateDate",
            "RateToInr",
            "ExchangeRate",
            "RateBaseCurrency",
            "RateQuoteCurrency",
            "BankAmount",
            "BankChargeAmount",
            "BankCurrency",
            "SettlementType",
            "BankAccountId",
            "BankReconciliationId",
            "SourceAccountId",
            "DestinationAccountId",
            "FromBankAccountId",
            "ToBankAccountId",
            "Direction",
            "SalesInvoiceId",
            "SalesCreditNoteId",
            "SalesInvoiceItemId",
            "BillId",
            "VendorCreditId",
            "TargetInvoiceId",
            "SourceInvoiceId",
            "ExpenseId",
            "ExpenseClaimId",
            "JournalEntryId",
            "AccountId",
            "SourceDocumentId",
            "SourceDocumentNumber",
            "Source",
            "ExpenseAccountId",
            "PayableAccountId",
            "PaymentAccountId",
            "DebitAccountId",
            "CreditAccountId",
            "CreatedBy",
            "ApprovedBy",
            "PaidBy",
            "ApprovedDate",
            "PaidDate",
            "PaymentReference",
            "CreatedDate",
            "ModifiedDate",
            "IssuedDate",
            "PostedDate",
            "VoidedDate",
            "VoidReason",
            "CancelledDate",
            "ReversedDate",
            "ReversalOfJournalEntryId",
            "ReversalOfTransactionId",
            "LineNumber",
            "ServiceName",
            "Quantity",
            "Unit",
            "UnitPrice",
            "DiscountAmount",
            "DiscountType",
            "DiscountValue",
            "TaxSettingId",
            "TaxSettingSnapshotJson",
            "UsesTaxSettings",
            "AccountingReversalPending",
            "TaxTypeId",
            "Rate",
            "EffectiveFrom",
            "EffectiveTo",
            "ComponentsJson",
            "TaxRate",
            "TaxAmount",
            "LineTotal",
            "LineSubTotal",
            "DebitAmount",
            "CreditAmount",
            "BaseDebitAmount",
            "BaseCreditAmount",
            "FileName",
            "ContentType",
            "Size",
            "OpeningBalance",
            "OpeningDate",
            "StatementBalance",
            "BookBalance",
            "Difference",
            "IsReconciled",
            "CreditAmount",
            "ApplicationDate"
        };
        public static Dictionary<string, object?> Snapshot(PropertyValues values) => values.Properties.Where(property => Fields.Contains(property.Name)).ToDictionary(property => property.Name, property => values[property]);
        public static async Task WriteAsync(
            DbContext context,
            string entityType,
            string entityId,
            string action,
            Dictionary<string, object?>? before,
            Dictionary<string, object?>? after,
            CancellationToken cancellationToken
        )
        {
            var mySqlAudit = context is AuditedDbContext { UsesMySqlAudit: true };
            if (!context.Database.IsSqlServer() && !mySqlAudit)
            {
                return;
            }

            var http = new HttpContextAccessor().HttpContext;
            var identity = http?.User;
            var authenticated = identity?.Identity?.IsAuthenticated == true;
            var actor = authenticated ? identity!.FindFirstValue(ClaimTypes.NameIdentifier) ?? identity!.FindFirstValue("sub") : null;
            actor ??= http?.Items[VerifiedActorItem] as string;
            var kind = actor != null ? "Authenticated" : http == null ? "System" : "Unattributed";
            if (actor == null && http?.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true)
            {
                var declared = http.Request.Headers["X-Claim-Operator"].ToString().Trim();
                if (!string.IsNullOrWhiteSpace(declared))
                {
                    actor = declared;
                    kind = "Local operator (unverified)";
                }
            }

            actor ??= kind == "System" ? "System / background process" : "Identity unavailable";
            actor = actor[..Math.Min(actor.Length, 200)];
            var snapshot = after ?? before;

            if (entityType == "SalesInvoicePayment" &&
                int.TryParse(snapshot?.GetValueOrDefault("SalesInvoiceId")?.ToString(), out var invoiceId))
            {
                var invoiceQuery = mySqlAudit
                    ? "SELECT Branch, ClientName FROM sales__SalesInvoices WHERE Id = {0}"
                    : "SELECT Branch, ClientName FROM sales.SalesInvoices WHERE Id = {0}";
                var invoice = await context.Database.SqlQueryRaw<SalesInvoiceAuditContext>(
                    invoiceQuery, invoiceId).SingleOrDefaultAsync(cancellationToken);

                if (invoice != null)
                {
                    foreach (var values in new[] { before, after })
                    {
                        if (values == null)
                        {
                            continue;
                        }

                        values["Branch"] = invoice.Branch;
                        values["ClientName"] = invoice.ClientName;
                    }
                }
            }

            var branch = snapshot?.GetValueOrDefault("Branch")?.ToString();
            int? companyId = int.TryParse(snapshot?.GetValueOrDefault("CompanyId")?.ToString(), out var company) ? company : null;
            var service = context.GetType().Assembly.GetName().Name ?? "Unknown service";

            if (service == "BankingService.API" && !companyId.HasValue &&
                entityType == "BankStatementLine" &&
                int.TryParse(snapshot?.GetValueOrDefault("BankReconciliationId")?.ToString(), out var reconciliationId))
            {
                companyId = await context.Database.SqlQueryRaw<int>(
                    "SELECT CompanyId AS Value FROM banking.BankReconciliations WHERE Id = {0}",
                    reconciliationId
                ).Select(value => (int?)value).SingleOrDefaultAsync(cancellationToken);
            }

            // Accounting company IDs can resolve a branch only when the mapping is unique.
            // Never infer a branch from currency or from an unrelated service's company ID.
            if (string.IsNullOrWhiteSpace(branch) && companyId.HasValue &&
                (service == "AccountingService.API" || service == "BankingService.API"))
            {
                var mappedBranches = await context.Database.SqlQueryRaw<string>(
                    """
                    IF COL_LENGTH(N'amnikon.Branches', N'AccountingCompanyId') IS NOT NULL
                        EXEC sp_executesql
                            N'SELECT MIN(Name) AS Value FROM amnikon.Branches WHERE AccountingCompanyId = @CompanyId GROUP BY AccountingCompanyId HAVING COUNT(*) = 1',
                            N'@CompanyId int', @CompanyId = {0};
                    ELSE
                        SELECT CAST(NULL AS nvarchar(100)) AS Value WHERE 1 = 0;
                    """, companyId.Value
                ).ToListAsync(cancellationToken);

                if (mappedBranches.Count == 1)
                {
                    branch = mappedBranches[0];
                }
            }
            var beforeJson = before == null ? null : JsonSerializer.Serialize(before, JsonOptions);
            var afterJson = after == null ? null : JsonSerializer.Serialize(after, JsonOptions);
            var correlation = http?.TraceIdentifier;
            if (mySqlAudit)
            {
                var atUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO audit__Events (AtUtc, Service, EntityType, EntityId, Action, Actor, ActorKind,
                        Branch, CompanyId, CorrelationId, BeforeJson, AfterJson)
                    VALUES ({atUtc}, {service}, {entityType}, {entityId}, {action}, {actor}, {kind},
                        {branch}, {companyId}, {correlation}, {beforeJson}, {afterJson})
                    """, cancellationToken);
                return;
            }

            await context.Database.ExecuteSqlInterpolatedAsync(
                $@"
                IF OBJECT_ID(N'audit.Events', N'U') IS NOT NULL
                INSERT INTO audit.Events (AtUtc, Service, EntityType, EntityId, Action, Actor, ActorKind,
                    Branch, CompanyId, CorrelationId, BeforeJson, AfterJson)
                VALUES ({DateTimeOffset.UtcNow}, {service}, {entityType}, {entityId}, {action}, {actor}, {kind},
                    {branch}, {companyId}, {correlation}, {beforeJson}, {afterJson});",
                cancellationToken
            );
        }
    }

    public abstract class AuditedDbContext : DbContext
    {
        internal virtual bool UsesMySqlAudit => false;
        protected AuditedDbContext(DbContextOptions options) : base(options)
        {
        }

        public override int SaveChanges() => SaveChanges(true);
        public override int SaveChanges(bool acceptAllChangesOnSuccess) => SaveChangesAsync(acceptAllChangesOnSuccess).GetAwaiter().GetResult();
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => SaveChangesAsync(true, cancellationToken);
        public override async Task<int> SaveChangesAsync(
            bool acceptAllChangesOnSuccess,
            CancellationToken cancellationToken = default
        )
        {
            ChangeTracker.DetectChanges();
            var changes = ChangeTracker.Entries().Where(entry => entry.Metadata.GetSchema() != "audit" && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).Select(entry => new { Entry = entry, State = entry.State, ExcludedChanges = entry.Properties.Where(property => property.IsModified && !property.Metadata.IsConcurrencyToken && !FinanceAudit.Fields.Contains(property.Metadata.Name)).Select(property => property.Metadata.Name).Order().ToArray(), Before = entry.State == EntityState.Added ? null : FinanceAudit.Snapshot(entry.OriginalValues) }).ToList();
            if (!changes.Any() || (!Database.IsSqlServer() && !UsesMySqlAudit))
            {
                return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            }

            var ownTransaction = Database.CurrentTransaction == null;
            await using var transaction = ownTransaction ? await Database.BeginTransactionAsync(cancellationToken) : null;
            try
            {
                var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess && !UsesMySqlAudit, cancellationToken);
                foreach (var change in changes)
                {
                    var after = change.State == EntityState.Deleted ? null : FinanceAudit.Snapshot(change.Entry.CurrentValues);
                    if (change.State == EntityState.Modified && change.ExcludedChanges.Length > 0)
                    {
                        after!["Other fields changed (values excluded)"] = string.Join(", ", change.ExcludedChanges);
                    }

                    if (change.State == EntityState.Modified && JsonSerializer.Serialize(change.Before) == JsonSerializer.Serialize(after))
                    {
                        continue;
                    }

                    var key = change.Entry.Metadata.FindPrimaryKey();
                    if (key == null)
                    {
                        continue;
                    }

                    var id = string.Join(
                                            "/",
                                            key.Properties.Select(property => change.Entry.Property(property.Name).CurrentValue?.ToString())
                                        );
                    var action = change.State == EntityState.Added ? "Created" : change.State == EntityState.Deleted ? "Deleted" : "Updated";
                    if (change.Before?.GetValueOrDefault("Status")?.ToString() != after?.GetValueOrDefault("Status")?.ToString() && change.State == EntityState.Modified)
                    {
                        action = "Status changed";
                    }

                    await FinanceAudit.WriteAsync(this, change.Entry.Metadata.ClrType.Name, id, action, change.Before, after, cancellationToken);
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                if (UsesMySqlAudit && acceptAllChangesOnSuccess)
                {
                    ChangeTracker.AcceptAllChanges();
                }

                return result;
            }
            catch
            {
                if (transaction != null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }

                throw;
            }
        }
    }
}
