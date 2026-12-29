using AccountingService.API.Data;
using AccountingService.API.Database;
using AccountingService.API.Models;
using AccountingService.API.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var database = "FinanceAuditFilterChecks_" + Guid.NewGuid().ToString("N");
var connection = "Server=(localdb)\\MSSQLLocalDB;Database=" + database + ";Trusted_Connection=True;TrustServerCertificate=True";
await using var context = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection).Options);
var created = false;
try
{
    await using (var master = new SqlConnection("Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True"))
    {
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandText = "CREATE DATABASE [" + database + "]";
        await command.ExecuteNonQueryAsync();
        created = true;
    }
    await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA audit");
    await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA amnikon");
    await context.Database.ExecuteSqlRawAsync("""
        CREATE TABLE amnikon.Branches(Name nvarchar(100),AccountingCompanyId int);
        INSERT amnikon.Branches VALUES('Turbhe',2);
        CREATE TABLE audit.Events(
            Id bigint IDENTITY PRIMARY KEY,AtUtc datetimeoffset NOT NULL,Service nvarchar(100) NOT NULL,
            EntityType nvarchar(100) NOT NULL,EntityId nvarchar(200) NOT NULL,Action nvarchar(40) NOT NULL,
            Actor nvarchar(200) NOT NULL,ActorKind nvarchar(50) NOT NULL,Branch nvarchar(100) NULL,
            CompanyId int NULL,CorrelationId nvarchar(100) NULL,BeforeJson nvarchar(max) NULL,AfterJson nvarchar(max) NULL);
        """);
    AuditEvent Event(string id, string? before, string? after, string type = "PaymentBankingLink", string action = "Updated") => new()
    {
        EntityId = id, EntityType = type, Action = action, Service = "BankingService.API",
        Actor = "System / background process", ActorKind = "System", CompanyId = 2,
        AtUtc = DateTimeOffset.UtcNow, BeforeJson = before, AfterJson = after
    };
    var rows = new[]
    {
        Event("routine", "{\"Amount\":85,\"State\":\"Posted\"}", "{\"Amount\":85,\"State\":\"Posted\",\"Other fields changed (values excluded)\":\"NextAttemptAtUtc, UpdatedAtUtc\"}"),
        Event("timestamp-values", "{\"Amount\":85,\"NextAttemptAtUtc\":\"old\"}", "{\"Amount\":85,\"NextAttemptAtUtc\":\"new\"}"),
        Event("amount-changed", "{\"Amount\":85}", "{\"Amount\":999,\"Other fields changed (values excluded)\":\"NextAttemptAtUtc, UpdatedAtUtc\"}"),
        Event("invalid", "", "invalid JSON"),
        Event("unknown-fields", "{\"Amount\":85}", "{\"Amount\":85,\"Other fields changed (values excluded)\":\"Reference\"}"),
        Event("case-change", "{\"Currency\":\"usd\"}", "{\"Currency\":\"USD\"}"),
        Event("snapshot", null, "{\"Amount\":85}", "Expense", "Snapshot"),
        Event("expense", null, "{\"Amount\":600}", "Expense", "Created")
    };
    context.AuditEvents.AddRange(rows);
    await context.SaveChangesAsync();
    var beforeFacts = await context.AuditEvents.AsNoTracking().OrderBy(row => row.Id).Select(row => new { row.Id, row.BeforeJson, row.AfterJson }).ToListAsync();
    await context.Database.ExecuteSqlRawAsync(AuditHistoryPerformanceSql.Create);
    await context.Database.ExecuteSqlRawAsync(AuditHistoryPerformanceSql.Create);
    var afterFacts = await context.AuditEvents.AsNoTracking().OrderBy(row => row.Id).Select(row => new { row.Id, row.BeforeJson, row.AfterJson }).ToListAsync();
    Check(beforeFacts.SequenceEqual(afterFacts), "Adding and retrying the performance index preserves every original audit fact");
    var technical = await AuditActivityFilter.Apply(context, "Technical").Select(row => row.EntityId).Order().ToListAsync();
    Check(technical.SequenceEqual(new[] { "routine", "timestamp-values" }), "Fast and fallback technical updates are included exactly once");
    var business = await AuditActivityFilter.Apply(context, "Business").Select(row => row.EntityId).Order().ToListAsync();
    Check(business.SequenceEqual(new[] { "amount-changed", "case-change", "expense", "invalid", "unknown-fields" }),
        "Financial changes, malformed history and unknown edits stay visible as business changes");
    Check(await AuditActivityFilter.Apply(context, "All").CountAsync() == rows.Length, "All activity retains every record");
    Check(await AuditActivityFilter.Apply(context, "Snapshots").CountAsync() == 1, "Existing snapshots remain accessible");
    Check(await AuditActivityFilter.Apply(context, "Business").Where(row => row.CompanyId == 99).CountAsync() == 0,
        "Company predicates compose with the indexed activity query");
    Check((await AuditActivityFilter.Apply(context, "Technical").OrderByDescending(row => row.Id).Take(1).ToListAsync()).Count == 1,
        "Sorting and pagination compose with technical activity UNION queries");
    Check((await AuditActivityFilter.Apply(context, "Technical").Select(row => row.Branch).Distinct().ToListAsync()).Single() == "Turbhe",
        "Unique company branch display fallback remains available");
    var newEvent = Event("after-index", null, "{\"Amount\":10}", "Expense", "Created");
    context.AuditEvents.Add(newEvent);
    await context.SaveChangesAsync();
    Check(await AuditActivityFilter.Apply(context, "Business").AnyAsync(row => row.EntityId == "after-index"),
        "Normal application writes work with the computed-column index installed");
    Console.WriteLine("Audit activity performance checks passed. No live records changed.");
}
finally
{
    if (created)
    {
        await context.Database.EnsureDeletedAsync();
    }
}

static void Check(bool condition, string description)
{
    if (!condition)
    {
        throw new InvalidOperationException("FAIL: " + description);
    }
    Console.WriteLine("PASS: " + description);
}
