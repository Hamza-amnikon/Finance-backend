using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SalesEstimateService.API.Data;
var configuration = new ConfigurationBuilder().AddUserSecrets(typeof(SalesEstimateDbContext).Assembly).Build();
var connection = configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Missing database connection.");
await using var context = new SalesEstimateDbContext(new DbContextOptionsBuilder<SalesEstimateDbContext>().UseSqlServer(connection).Options);
if (args.Contains("--apply"))
{
    await context.Database.ExecuteSqlRawAsync("""
        IF COL_LENGTH(N'estimates.SalesEstimates', N'EmailSentAtUtc') IS NULL
            ALTER TABLE estimates.SalesEstimates ADD EmailSentAtUtc datetime2 NULL;
        """);
}
var count = await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.columns WHERE object_id = OBJECT_ID(N'estimates.SalesEstimates') AND name = N'EmailSentAtUtc'").SingleAsync();
Console.WriteLine("Quotation email tracking column available: " + (count == 1));
Console.WriteLine("Model snapshot current: " + !context.Database.HasPendingModelChanges());
