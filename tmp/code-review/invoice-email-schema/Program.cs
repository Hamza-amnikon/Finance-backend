using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SalesInvoiceService.API.Data;
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "SalesInvoiceService.API"))
    .AddJsonFile("appsettings.json")
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddUserSecrets(typeof(SalesInvoiceDbContext).Assembly)
    .AddEnvironmentVariables()
    .Build();
var connection = configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Missing database connection.");
var safeConnection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection) { ConnectTimeout = 8 };
if (args.Contains("--diagnose"))
{
    Console.WriteLine("Invoice database server: " + safeConnection.DataSource);
    Console.WriteLine("Invoice database name: " + safeConnection.InitialCatalog);
    Console.WriteLine("Integrated authentication: " + safeConnection.IntegratedSecurity);
    Console.WriteLine("Configured provider: " + (configuration["Database:Provider"] ?? "SqlServer"));
    var quotationConfiguration = new ConfigurationBuilder().AddUserSecrets("merit-sales-estimate-service").Build();
    var quotationConnection = quotationConfiguration.GetConnectionString("DefaultConnection");
    if (!string.IsNullOrEmpty(quotationConnection))
    {
        var other = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(quotationConnection);
        Console.WriteLine("Quotation uses the same database server: " + (other.DataSource == safeConnection.DataSource));
        Console.WriteLine("Quotation uses the same database name: " + (other.InitialCatalog == safeConnection.InitialCatalog));
    }
    return;
}
await using var context = new SalesInvoiceDbContext(new DbContextOptionsBuilder<SalesInvoiceDbContext>().UseSqlServer(safeConnection.ConnectionString).Options);
if (args.Contains("--branch-read-check"))
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var branch = await new SalesInvoiceService.API.Repositories.BranchRepository(context)
        .GetByNameAsync("Turbhe", CancellationToken.None);
    Console.WriteLine("Active branch lookup succeeded: " + (branch != null));
    Console.WriteLine("Branch lookup duration (ms): " + timer.ElapsedMilliseconds);
    return;
}
if (args.Contains("--apply"))
{
    await context.Database.ExecuteSqlRawAsync("""
        IF COL_LENGTH(N'sales.SalesInvoices', N'EmailSentAtUtc') IS NULL
            ALTER TABLE sales.SalesInvoices ADD EmailSentAtUtc datetime2 NULL;
        """);
}
var count = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.columns WHERE object_id = OBJECT_ID(N'sales.SalesInvoices') AND name = N'EmailSentAtUtc'").SingleAsync();
Console.WriteLine("Invoice email tracking column available: " + (count == 1));
Console.WriteLine("Model snapshot current: " + !context.Database.HasPendingModelChanges());
