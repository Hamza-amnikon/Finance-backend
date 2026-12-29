using System.Diagnostics;
using AccountingService.API.Data;
using AccountingService.API.Database;
using AccountingService.API.Services;
using AccountingService.API.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

// Diagnostic reads only. Never insert, edit or delete audit or financial records.
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json")
    .AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly)
    .AddEnvironmentVariables()
    .Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ConnectTimeout = 10
};
await using var context = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>()
    .UseSqlServer(connection.ConnectionString, sql => sql.CommandTimeout(15)).Options);
Console.WriteLine("Audit history diagnostic.");
if (args.Contains("--api"))
{
    var controller = new AuditHistoryController(context, new DiagnosticAccess(), NullLogger<AuditHistoryController>.Instance)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
    };
    foreach (var activity in new[] { "Business", "Technical", "All", "Snapshots" })
    {
        controller.HttpContext.Request.Path = "/api/audit-history";
        var timer = Stopwatch.StartNew();
        var list = await controller.Get(new AuditHistoryQuery
        {
            Activity = activity,
            From = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(5.5)),
            Before = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.FromHours(5.5))
        }, default);
        if (list is not OkObjectResult)
        {
            throw new InvalidOperationException(activity + " audit list failed: " + (list as ObjectResult)?.StatusCode);
        }
        Console.WriteLine("PASS " + activity + " controller list (" + timer.ElapsedMilliseconds + " ms)");
        timer.Restart();
        if (await controller.Lookups(activity, default) is not OkObjectResult)
        {
            throw new InvalidOperationException(activity + " audit filter lookups failed.");
        }
        Console.WriteLine("PASS " + activity + " filter lookups (" + timer.ElapsedMilliseconds + " ms)");
    }
    controller.HttpContext.Request.Path = "/api/audit-history/export";
    var export = await controller.Export(new AuditHistoryQuery { Activity = "Business" }, default);
    if (export is not FileContentResult file || file.FileContents.Length == 0)
    {
        throw new InvalidOperationException("Business audit export failed.");
    }
    Console.WriteLine("PASS Business activity CSV export (contents not printed).");
    Console.WriteLine("Pending migration metadata: " + string.Join(", ", await context.Database.GetPendingMigrationsAsync()));
    return;
}
if (args.Contains("--apply-index"))
{
    if (connection.InitialCatalog != "SparkFinance")
    {
        throw new InvalidOperationException("Index installation is restricted to the reviewed SparkFinance database.");
    }
    var factsBefore = await context.AuditEvents.AsNoTracking().OrderBy(row => row.Id).Take(100)
        .Select(row => new { row.Id, row.BeforeJson, row.AfterJson }).ToListAsync();
    var expensesBefore = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM expenses.Expenses").SingleAsync();
    var journalsBefore = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM accounting.JournalEntries").SingleAsync();
    var bankBefore = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync();
    Console.WriteLine("Installing the audit-only performance index. No audit events or financial records will be deleted or edited.");
    context.Database.SetCommandTimeout(300);
    await context.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 15000; " + AuditHistoryPerformanceSql.Create);
    var factsAfter = await context.AuditEvents.AsNoTracking().OrderBy(row => row.Id).Take(100)
        .Select(row => new { row.Id, row.BeforeJson, row.AfterJson }).ToListAsync();
    if (!factsBefore.SequenceEqual(factsAfter) ||
        expensesBefore != await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM expenses.Expenses").SingleAsync() ||
        journalsBefore != await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM accounting.JournalEntries").SingleAsync() ||
        bankBefore != await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM banking.BankTransactions").SingleAsync())
    {
        throw new InvalidOperationException("Concurrent data changes need review.");
    }
    Console.WriteLine("Performance index installed. Original audit snapshots and financial record counts are unchanged.");
    context.Database.SetCommandTimeout(20);
}

if (args.Contains("--server"))
{
    Console.WriteLine(await context.Database.SqlQuery<string>($"SELECT CAST(SERVERPROPERTY('Edition') AS nvarchar(128)) + N' / ' + CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS Value").SingleAsync());
    return;
}
var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(5.5));
if (args.Contains("--fast"))
{
    var original = (string)typeof(AuditActivityFilter).GetField("Technical", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
        .GetRawConstantValue()!;
    const string fast = """
        e.EntityType=N'PaymentBankingLink' AND e.Action=N'Updated' AND e.ActorKind=N'System'
        AND ISJSON(e.BeforeJson)=1 AND ISJSON(e.AfterJson)=1
        AND e.AfterJson COLLATE Latin1_General_100_BIN2 =
            (LEFT(e.BeforeJson, CASE WHEN LEN(e.BeforeJson)>0 THEN LEN(e.BeforeJson)-1 ELSE 0 END)
            + N',"Other fields changed (values excluded)":"NextAttemptAtUtc, UpdatedAtUtc"' + NCHAR(125)) COLLATE Latin1_General_100_BIN2
        """;
    foreach (var predicate in new[] { fast, "e.Action<>N'Snapshot' AND CASE WHEN " + fast + " THEN 0 WHEN " + original + " THEN 0 ELSE 1 END=1" })
    {
        var timer = Stopwatch.StartNew();
        try
        {
            Console.WriteLine("Fast path count: " + await context.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM audit.Events e WHERE " + predicate).SingleAsync()
                + " (" + timer.ElapsedMilliseconds + " ms)");
        }
        catch (SqlException exception)
        {
            Console.WriteLine("Fast path SQL failure " + exception.Number + " (" + timer.ElapsedMilliseconds + " ms)");
        }
    }
    return;
}
if (args.Contains("--paging"))
{
    foreach (var activity in new[] { "Business", "Technical" })
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var page = await AuditActivityFilter.Apply(context, activity).Where(row => row.AtUtc >= from)
                .OrderByDescending(row => row.Id).Take(26).Select(row => row.Id).ToListAsync();
            Console.WriteLine(activity + " look-ahead page: " + page.Count + " (" + timer.ElapsedMilliseconds + " ms)");
        }
        catch (SqlException exception)
        {
            Console.WriteLine(activity + " page SQL failure " + exception.Number + " (" + timer.ElapsedMilliseconds + " ms)");
        }
    }
    var metadataTimer = Stopwatch.StartNew();
    var metadata = await AuditActivityFilter.Apply(context, "All").Select(row => new { row.Service, row.EntityType, row.Action, row.Branch })
        .Distinct().ToListAsync();
    Console.WriteLine("Unclassified lookup metadata: " + metadata.Count + " (" + metadataTimer.ElapsedMilliseconds + " ms)");
    return;
}
foreach (var activity in new[] { "All", "Business", "Technical", "Snapshots" })
{
    var timer = Stopwatch.StartNew();
    try
    {
        var query = AuditActivityFilter.Apply(context, activity);
        Console.WriteLine(activity + " total: " + await query.CountAsync() + " (" + timer.ElapsedMilliseconds + " ms)");
        Console.WriteLine(activity + " December rows: " + await query.Where(row => row.AtUtc >= from)
            .OrderByDescending(row => row.Id).Take(25).Select(row => row.Id).CountAsync());
    }
    catch (SqlException exception)
    {
        Console.WriteLine(activity + " SQL failure " + exception.Number + ": " + exception.Message + " (" + timer.ElapsedMilliseconds + " ms)");
    }
}

internal sealed class DiagnosticAccess : IAccountingPageAccess
{
    public Task<LedgerAccess> GetAsync(HttpRequest request, string? permissionCode, CancellationToken cancellationToken)
    {
        // Local diagnostic only; no application session or financial data is changed.
        return Task.FromResult(new LedgerAccess(200, true, []));
    }
}